using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using MT_GRMS.Application.Auth.Dtos;
using MT_GRMS.Application.Auth.Validators;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Employees;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Entities.System;
using MT_GRMS.Domain.Enums;

namespace MT_GRMS.Application.Auth;

/// <summary>
/// Service xử lý đăng nhập, đăng ký cửa hàng, xác thực 2FA, quên mật khẩu và cấp phát phiên JWT.
/// </summary>
public class AuthService : IAuthService
{
    private const int MaxOtpFailedAttempts = 5;
    private const int MaxSendOtpPerWindow = 5;
    private static readonly TimeSpan SendOtpRateLimitWindow = TimeSpan.FromMinutes(10);

    private readonly IUserRepository _userRepository;
    private readonly IConfiguration? _configuration;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IEmailService? _emailService;
    private readonly IRegistrationOtpStore _otpStore;
    private readonly IEmployeeRepository? _employeeRepository;
    private readonly Admin.Services.IPlatformSettingService? _platformSettingService;

    public AuthService(
        IUserRepository userRepository,
        IConfiguration? configuration = null,
        IPasswordHasher? passwordHasher = null,
        IEmailService? emailService = null,
        IRegistrationOtpStore? registrationOtpStore = null,
        IEmployeeRepository? employeeRepository = null,
        Admin.Services.IPlatformSettingService? platformSettingService = null)
    {
        _userRepository = userRepository;
        _configuration = configuration;
        _passwordHasher = passwordHasher ?? new PasswordHasher();
        _emailService = emailService;
        _otpStore = registrationOtpStore ?? new FallbackInMemoryOtpStore();
        _employeeRepository = employeeRepository;
        _platformSettingService = platformSettingService;
    }

    // =========================================================================
    // 1. ĐĂNG NHẬP (LOGIN & 2FA OTP)
    // =========================================================================

    /// <summary>
    /// Bước 1 đăng nhập: kiểm tra tài khoản/mật khẩu; nếu chưa bật 2FA thì cấp phiên đăng nhập ngay,
    /// nếu đã bật 2FA thì tạo và gửi mã OTP 6 số qua Email.
    /// </summary>
    public async Task<SendLoginOtpResponse> SendLoginOtpAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AuthRequestValidation.EnsureValid(new LoginRequestValidator(), request);

        var user = await _userRepository.GetByUsernameAsync(request.UsernameOrEmail.Trim(), cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản hoặc mật khẩu không chính xác.");
        }

        await VerifyPasswordAsync(user, request.Password, cancellationToken);

        // Nếu tài khoản chưa bật 2FA -> đăng nhập và cấp phiên luôn
        if (!user.IsTwoFactorEnabled)
        {
            var session = await IssueLoginSessionAsync(user, request.TenantCode, cancellationToken);
            return new SendLoginOtpResponse(
                RequiresOtp: false,
                TempToken: string.Empty,
                MaskedEmail: string.Empty,
                TargetEmail: string.Empty,
                ExpiresInSeconds: 0,
                IsRealEmailSent: false,
                Message: "Đăng nhập thành công.",
                User: session.User,
                Session: session);
        }

        // Nếu tài khoản có bật 2FA -> sinh mã OTP 6 số và gửi qua Email
        string targetEmail;
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            targetEmail = user.Email.Trim();
        }
        else if (request.UsernameOrEmail.Contains('@'))
        {
            targetEmail = request.UsernameOrEmail.Trim();
        }
        else
        {
            targetEmail = $"{user.Username}@mtgrms.vn";
        }

        var fullName = string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName;
        var otpCode = GenerateSixDigitOtp();
        var tempToken = $"otp_login_{Guid.NewGuid():N}";
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(5);

        await _otpStore.SetLoginOtpAsync(new LoginOtpState(
            TempToken: tempToken,
            UserId: user.Id,
            TenantCode: request.TenantCode,
            OtpCode: otpCode,
            ExpiresAtUtc: expiresAtUtc,
            FailedAttempts: 0), cancellationToken);

        var isRealEmailSent = false;
        if (_emailService != null)
        {
            isRealEmailSent = await _emailService.SendLoginOtpAsync(targetEmail, fullName, otpCode, cancellationToken);
        }

        var isDevelopment = IsConfigDevelopment();
        if (!isRealEmailSent && !isDevelopment)
        {
            await _otpStore.RemoveLoginOtpAsync(tempToken, cancellationToken);
            throw new InvalidOperationException("Không thể gửi mã xác thực. Vui lòng thử lại sau.");
        }

        var maskedEmail = MaskEmailDisplay(targetEmail);
        var message = isRealEmailSent
            ? $"Mã xác thực OTP 6 chữ số đã được gửi tới email {maskedEmail}."
            : $"Đã tạo mã xác thực OTP đăng nhập cho email {maskedEmail}.";

        return new SendLoginOtpResponse(
            RequiresOtp: true,
            TempToken: tempToken,
            MaskedEmail: maskedEmail,
            TargetEmail: targetEmail,
            ExpiresInSeconds: 300,
            IsRealEmailSent: isRealEmailSent,
            Message: message,
            DevOtpCode: (isDevelopment && !isRealEmailSent) ? otpCode : null);
    }

    /// <summary>
    /// Bước 2 đăng nhập 2FA: xác thực mã Email OTP 6 số (tối đa 5 lần sai, hết hạn 5 phút) và cấp phiên đăng nhập.
    /// </summary>
    public async Task<LoginResponse> VerifyLoginOtpAsync(VerifyLoginOtpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AuthRequestValidation.EnsureValid(new VerifyLoginOtpRequestValidator(), request);

        var tempToken = request.TempToken.Trim();
        var entry = await _otpStore.GetLoginOtpAsync(tempToken, cancellationToken);
        if (entry == null)
        {
            throw new ArgumentException("Phiên xác thực OTP không tồn tại hoặc đã hết hạn. Vui lòng đăng nhập lại.");
        }

        if (entry.ExpiresAtUtc < DateTime.UtcNow)
        {
            await _otpStore.RemoveLoginOtpAsync(tempToken, cancellationToken);
            throw new ArgumentException("Mã OTP đăng nhập đã hết hạn (quá 5 phút). Vui lòng đăng nhập lại để nhận mã mới.");
        }

        var cleanOtp = request.OtpCode.Trim();
        if (!string.Equals(entry.OtpCode, cleanOtp, StringComparison.Ordinal))
        {
            var nextFailures = await _otpStore.IncrementLoginOtpFailureOrRemoveAsync(tempToken, MaxOtpFailedAttempts, cancellationToken);
            if (nextFailures >= MaxOtpFailedAttempts)
            {
                throw new ArgumentException("Bạn đã nhập sai mã OTP quá 5 lần. Phiên xác thực đã bị hủy, vui lòng đăng nhập lại.");
            }

            var remaining = MaxOtpFailedAttempts - nextFailures;
            throw new ArgumentException($"Mã xác thực Email OTP không chính xác (còn {remaining} lần thử).");
        }

        // Xóa mã OTP ngay sau khi xác thực thành công (chỉ dùng 1 lần)
        await _otpStore.RemoveLoginOtpAsync(tempToken, cancellationToken);

        var user = await _userRepository.GetByIdAsync(entry.UserId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản người dùng không tồn tại.");
        }

        return await IssueLoginSessionAsync(user, entry.TenantCode, cancellationToken);
    }

    // =========================================================================
    // 2. ĐĂNG KÝ CỬA HÀNG (REGISTER & OTP)
    // =========================================================================

    /// <summary>
    /// Bước 1 đăng ký cửa hàng: kiểm tra giới hạn gửi, kiểm tra trùng SĐT/Email và gửi mã Email OTP 6 số.
    /// </summary>
    public async Task<SendRegistrationOtpResponse> SendRegistrationOtpAsync(
        SendRegistrationOtpRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AuthRequestValidation.EnsureValid(new SendRegistrationOtpRequestValidator(), request);

        if (string.IsNullOrWhiteSpace(request.Email))
        {
            throw new ArgumentException("Vui lòng nhập email.");
        }

        var emailTrimmed = request.Email.Trim().ToLowerInvariant();
        if (!TryValidateEmail(emailTrimmed))
        {
            throw new ArgumentException("Địa chỉ email không đúng định dạng.");
        }

        if (!_otpStore.TryAcquireSendSlot(emailTrimmed, MaxSendOtpPerWindow, SendOtpRateLimitWindow, DateTime.UtcNow))
        {
            throw new InvalidOperationException("RATE_LIMIT_EXCEEDED: Bạn đã yêu cầu gửi mã OTP quá nhiều lần. Vui lòng thử lại sau ít phút.");
        }

        var normalizedPhone = NormalizePhoneKey(request.Phone ?? string.Empty);
        var isDuplicate = await _userRepository.ExistsByPhoneOrEmailAsync(normalizedPhone, emailTrimmed, cancellationToken);
        if (isDuplicate)
        {
            throw new ArgumentException("Số điện thoại hoặc email này đã được đăng ký cửa hàng trên hệ thống.");
        }

        var challengeId = $"regotp_{Guid.NewGuid():N}";
        var otpCode = GenerateSixDigitOtp();
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(5);

        string intent;
        if (!request.StartTrial.HasValue)
        {
            intent = "ANY";
        }
        else if (request.StartTrial.Value)
        {
            intent = "TRIAL";
        }
        else
        {
            intent = "NO_PLAN";
        }

        var fingerprint = ComputeRegistrationFingerprint(emailTrimmed, normalizedPhone, request.StoreName);

        var challengeState = new RegistrationOtpState(
            ChallengeId: challengeId,
            NormalizedEmail: emailTrimmed,
            OtpHash: HashChallengeOtp(challengeId, otpCode),
            Intent: intent,
            RequestFingerprint: fingerprint,
            State: RegistrationOtpStates.Pending,
            ReservedByIdempotencyKey: null,
            ExpiresAtUtc: expiresAtUtc,
            FailedAttempts: 0);

        await _otpStore.CreateAsync(challengeState, cancellationToken);

        var isRealEmailSent = false;
        if (_emailService != null)
        {
            isRealEmailSent = await _emailService.SendRegistrationOtpAsync(
                emailTrimmed,
                request.FullName ?? "Chủ cửa hàng",
                request.StoreName ?? "MT-GRMS",
                otpCode,
                cancellationToken);
        }

        var isDevelopment = IsDevelopmentEnvironment();
        if (!isRealEmailSent && !isDevelopment)
        {
            await _otpStore.RemoveAsync(challengeId, cancellationToken);
            throw new InvalidOperationException("Không thể gửi mã xác thực. Vui lòng thử lại sau.");
        }

        var maskedEmail = MaskEmailDisplay(emailTrimmed);
        var message = isRealEmailSent
            ? $"Mã xác thực Email OTP đã được gửi tới hộp thư {maskedEmail}."
            : $"Đã tạo mã xác thực Email OTP cho {maskedEmail}.";

        return new SendRegistrationOtpResponse(
            Success: true,
            Message: message,
            MaskedEmail: maskedEmail,
            ExpiresInSeconds: 300,
            IsRealEmailSent: isRealEmailSent,
            DevOtpCode: (!isRealEmailSent && isDevelopment) ? otpCode : null,
            ChallengeId: challengeId);
    }

    /// <summary>
    /// Bước 2 đăng ký cửa hàng: xác thực OTP và khởi tạo đồng thời Cửa hàng (Tenant), Chủ cửa hàng (User), Chi nhánh mặc định và AuditLog.
    /// </summary>
    public async Task<LoginResponse> RegisterTenantAsync(RegisterTenantRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AuthRequestValidation.EnsureValid(new RegisterTenantRequestValidator(), request);

        if (string.IsNullOrWhiteSpace(request.Email))
        {
            throw new ArgumentException("Vui lòng nhập email.");
        }

        var userEmail = request.Email.Trim().ToLowerInvariant();
        var normalizedPhone = NormalizePhoneKey(request.Phone);
        if (string.IsNullOrWhiteSpace(normalizedPhone))
        {
            throw new ArgumentException("Số điện thoại không hợp lệ.");
        }

        var isDuplicate = await _userRepository.ExistsByPhoneOrEmailAsync(normalizedPhone, userEmail, cancellationToken);
        if (isDuplicate)
        {
            throw new ArgumentException("Số điện thoại hoặc email đã được đăng ký trong hệ thống.");
        }

        var (challengeId, idempotencyKey) = await ValidateAndReserveRegistrationOtpAsync(
            request, userEmail, normalizedPhone, cancellationToken);

        // Tạo mã định danh cửa hàng (slug + hậu tố ngẫu nhiên)
        var cleanSlug = BuildCleanSlug(request.StoreName);
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var idSlug = TruncateSlug(cleanSlug, 30);
        var subSlug = TruncateSlug(cleanSlug, 80);
        var codePrefix = TruncateSlug(cleanSlug, 11);

        var tenantId = $"tenant_{idSlug}_{uniqueSuffix}";
        var tenantCode = $"{codePrefix.ToUpperInvariant()}-{uniqueSuffix.ToUpperInvariant()}";

        // Thiết lập gói dùng thử (nếu đăng ký qua luồng Trial)
        DateTime? trialStartedAt = null;
        DateTime? trialExpiresAt = null;
        if (request.StartTrial)
        {
            var trialDays = await ResolveTrialDaysAsync(cancellationToken);
            trialStartedAt = DateTime.UtcNow;
            trialExpiresAt = trialStartedAt.Value.AddDays(trialDays);
        }

        var tenant = new Tenant
        {
            Id = tenantId,
            Name = request.StoreName.Trim(),
            Subdomain = $"{subSlug}-{uniqueSuffix}",
            Code = tenantCode,
            Hotline = normalizedPhone,
            Status = "ACTIVE",
            CurrentPlan = request.StartTrial ? "TRIAL" : null,
            SubscriptionStatus = request.StartTrial ? "TRIAL" : "NO_PLAN",
            HasStaffManagementAddon = request.StartTrial,
            WalletBalance = 0m,
            TrialStartedAt = trialStartedAt,
            TrialExpiresAt = trialExpiresAt,
            SubscriptionExpiresAt = trialExpiresAt
        };

        var userId = $"usr_{Guid.NewGuid():N}";
        var refreshToken = GenerateRefreshToken();
        var user = new User
        {
            Id = userId,
            UserName = normalizedPhone,
            FullName = request.FullName.Trim(),
            Email = userEmail,
            NormalizedEmail = userEmail,
            Phone = normalizedPhone,
            NormalizedPhone = normalizedPhone,
            TrialConsumedAt = trialStartedAt,
            PasswordHash = _passwordHasher.HashPassword(request.Password),
            IsActive = true,
            IsAdmin = false,
            IsEmailVerified = true,
            IsTwoFactorEnabled = false,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            RefreshToken = HashRefreshToken(refreshToken),
            RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow
        };

        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            BranchCode = "BR-01",
            Name = "Cơ sở 1",
            Phone = normalizedPhone,
            IsHeadquarter = true,
            IsActive = true
        };

        var auditLog = new AuditLog
        {
            TenantId = tenantId,
            ActorId = userId,
            ActorName = user.FullName,
            ActorRole = UserRoleNames.StoreOwner,
            ActionType = request.StartTrial ? "TRIAL_ACTIVATED" : "TENANT_REGISTERED",
            TargetEntity = "Tenant",
            TargetId = tenantId,
            NewValuesJson = JsonSerializer.Serialize(new
            {
                idempotencyKey,
                challengeId,
                startTrial = request.StartTrial,
                subscriptionStatus = tenant.SubscriptionStatus,
                trialStartedAt = tenant.TrialStartedAt,
                trialExpiresAt = tenant.TrialExpiresAt
            })
        };

        try
        {
            await _userRepository.RegisterStoreOwnerAsync(user, tenant, branch, auditLog, cancellationToken);
        }
        catch
        {
            await _otpStore.ReleaseReservationAsync(challengeId, idempotencyKey, DateTime.UtcNow, cancellationToken);
            throw;
        }

        await _otpStore.ConsumeAsync(challengeId, idempotencyKey, cancellationToken);

        var expiresAt = GetJwtExpiresAt();
        var accessToken = GenerateJwtToken(
            user.Id, user.UserName, user.Email, UserRoleNames.StoreOwner,
            tenant.Id, isAdmin: false, expiresAt, branch.Id, user.SecurityStamp, user.FullName);

        var userInfo = new UserInfo(
            Id: user.Id,
            Username: user.UserName,
            FullName: user.FullName,
            Email: user.Email,
            RoleName: UserRoleNames.StoreOwner,
            BranchId: branch.Id,
            TenantId: tenant.Id,
            IsAdmin: false,
            IsTwoFactorEnabled: user.IsTwoFactorEnabled,
            Phone: user.Phone);

        return new LoginResponse(
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            ExpiresAt: expiresAt,
            User: userInfo,
            RefreshExpiresAt: user.RefreshTokenExpiryTime);
    }

    // =========================================================================
    // 3. QUẢN LÝ PHIÊN (REFRESH TOKEN, CURRENT USER, LOGOUT)
    // =========================================================================

    /// <summary>
    /// Kiểm tra RefreshToken còn hạn và xoay vòng cấp cặp AccessToken + RefreshToken mới (Token Rotation).
    /// </summary>
    public async Task<LoginResponse> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            throw new ArgumentException("RefreshToken không được để trống.");
        }

        if (request.RefreshToken.Length > 256)
        {
            throw new UnauthorizedAccessException("RefreshToken không hợp lệ.");
        }

        var tokenHash = HashRefreshToken(request.RefreshToken);
        var matchingUsers = await _userRepository.FindAsync(
            u => u.RefreshToken == tokenHash
                 || (u.RefreshToken != null && !u.RefreshToken.StartsWith("sha256:") && u.RefreshToken == request.RefreshToken),
            cancellationToken);

        var user = matchingUsers.FirstOrDefault();
        if (user == null || user.RefreshTokenExpiryTime == null || user.RefreshTokenExpiryTime <= DateTime.UtcNow)
        {
            throw new UnauthorizedAccessException("Phiên đăng nhập đã hết hạn hoặc RefreshToken không hợp lệ. Vui lòng đăng nhập lại.");
        }

        return await IssueSessionInternalAsync(user, tenantCode: null, updateLastLogin: false, cancellationToken);
    }

    /// <summary>
    /// Lấy thông tin hồ sơ người dùng hiện tại (UserInfo) theo userId nếu tài khoản và cửa hàng còn hoạt động.
    /// </summary>
    public async Task<UserInfo?> GetCurrentUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null || !user.IsActive)
        {
            return null;
        }

        var (tenantId, tenantUser) = ResolveTenant(user, null);
        if (tenantUser != null && !tenantUser.IsActive)
        {
            return null;
        }

        var userRole = ResolveUserRole(user, tenantUser);
        var role = userRole.ToStringRole();
        var isAdmin = userRole == UserRole.Admin;
        var branchId = await ResolveBranchAsync(user, userRole, tenantId, cancellationToken);

        return BuildUserInfo(user, role, branchId, tenantId, isAdmin);
    }

    /// <summary>
    /// Đăng xuất: xoay SecurityStamp và xóa RefreshToken trong DB để thu hồi ngay các phiên đăng nhập cũ.
    /// </summary>
    public async Task RevokeRefreshTokenAsync(string userId, CancellationToken cancellationToken = default, string? refreshToken = null)
    {
        User? user = null;

        if (!string.IsNullOrWhiteSpace(refreshToken) && refreshToken.Length <= 256)
        {
            var tokenHash = HashRefreshToken(refreshToken);
            var matches = await _userRepository.FindAsync(
                u => u.RefreshToken == tokenHash
                     || (u.RefreshToken != null && !u.RefreshToken.StartsWith("sha256:") && u.RefreshToken == refreshToken),
                cancellationToken);
            user = matches.FirstOrDefault();
        }
        else if (!string.IsNullOrWhiteSpace(userId))
        {
            user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        }

        if (user == null)
        {
            return;
        }

        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.RefreshToken = null;
        user.RefreshTokenExpiryTime = null;
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync(cancellationToken);
    }

    // =========================================================================
    // 4. CÀI ĐẶT 2FA, HỒ SƠ CÁ NHÂN & ĐỔI MẬT KHẨU
    // =========================================================================

    /// <summary>
    /// Lấy trạng thái bật/tắt xác thực 2 lớp (2FA), email đã che và trạng thái xác minh email của tài khoản.
    /// </summary>
    public async Task<TwoFactorStatusResponse> GetTwoFactorStatusAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản không tồn tại.");
        }

        return new TwoFactorStatusResponse(user.IsTwoFactorEnabled, MaskEmailDisplay(user.Email), user.IsEmailVerified);
    }

    /// <summary>
    /// Kiểm tra mật khẩu hiện tại và gửi mã OTP 6 số qua Email để xác nhận yêu cầu bật hoặc tắt 2FA.
    /// </summary>
    public async Task<TwoFactorChallengeResponse> CreateTwoFactorChallengeAsync(string userId, TwoFactorChallengeRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản không tồn tại.");
        }

        if (request.Enabled && !user.IsEmailVerified)
        {
            throw new ArgumentException("Hãy xác minh email trước khi bật xác thực 2 lớp.");
        }

        await VerifyPasswordAsync(user, request.CurrentPassword, cancellationToken);

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            throw new ArgumentException("Tài khoản chưa có email để nhận mã xác thực.");
        }

        var otp = GenerateSixDigitOtp();
        var token = $"otp_2fa_settings_{Guid.NewGuid():N}";
        await _otpStore.SetTwoFactorSettingsOtpAsync(
            new TwoFactorSettingsOtpState(token, user.Id, request.Enabled, otp, DateTime.UtcNow.AddMinutes(5)),
            cancellationToken);

        var sent = _emailService != null && await _emailService.SendTwoFactorSettingsOtpAsync(user.Email, user.FullName, otp, cancellationToken);
        var isDevelopment = IsConfigDevelopment();
        if (!sent && !isDevelopment)
        {
            await _otpStore.RemoveTwoFactorSettingsOtpAsync(token, cancellationToken);
            throw new InvalidOperationException("Không thể gửi mã xác thực. Vui lòng thử lại sau.");
        }

        return new TwoFactorChallengeResponse(token, MaskEmailDisplay(user.Email), 300, (isDevelopment && !sent) ? otp : null);
    }

    /// <summary>
    /// Xác thực mã OTP cài đặt 2FA và cập nhật trạng thái bật/tắt 2FA mới cho tài khoản.
    /// </summary>
    public async Task<TwoFactorStatusResponse> ConfirmTwoFactorChallengeAsync(string userId, TwoFactorConfirmRequest request, CancellationToken cancellationToken = default)
    {
        var challenge = await _otpStore.TakeTwoFactorSettingsOtpAsync(request.ChallengeToken.Trim(), cancellationToken);
        if (challenge == null || challenge.UserId != userId)
        {
            throw new UnauthorizedAccessException("Phiên xác thực không hợp lệ hoặc đã được sử dụng.");
        }

        if (challenge.ExpiresAtUtc < DateTime.UtcNow || !string.Equals(challenge.OtpCode, request.OtpCode.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("Mã xác thực không chính xác hoặc đã hết hạn.");
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản không tồn tại.");
        }

        user.IsTwoFactorEnabled = challenge.Enabled;
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync(cancellationToken);

        return new TwoFactorStatusResponse(user.IsTwoFactorEnabled, MaskEmailDisplay(user.Email), user.IsEmailVerified);
    }

    /// <summary>
    /// Đổi mật khẩu tài khoản đang đăng nhập, xoay SecurityStamp để thu hồi các thiết bị khác và cấp lại phiên hiện tại.
    /// </summary>
    public async Task<LoginResponse> ChangePasswordAsync(string userId, ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new UnauthorizedAccessException("Chưa xác thực danh tính.");
        }

        ArgumentNullException.ThrowIfNull(request);
        AuthRequestValidation.EnsureValid(new ChangePasswordRequestValidator(), request);

        if (string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal))
        {
            throw new ArgumentException("PASSWORD_SAME_AS_OLD: Mật khẩu mới không được trùng với mật khẩu hiện tại.");
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản người dùng không tồn tại.");
        }

        var (_, tenantUser) = ResolveTenant(user, null);
        await EnsureAccountActiveAsync(user, tenantUser, cancellationToken);

        try
        {
            await VerifyPasswordAsync(user, request.CurrentPassword, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            throw new ArgumentException("INVALID_CURRENT_PASSWORD: Mật khẩu hiện tại không chính xác.");
        }

        user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await _otpStore.RemovePasswordResetOtpAsync(user.Id, cancellationToken);

        return await IssueLoginSessionAsync(user, null, cancellationToken);
    }

    /// <summary>
    /// Cập nhật họ tên và số điện thoại cá nhân của tài khoản đang đăng nhập (có kiểm tra trùng SĐT).
    /// </summary>
    public async Task<UserInfo> UpdateProfileAsync(string userId, UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new UnauthorizedAccessException("Chưa xác thực danh tính người dùng.");
        }

        ArgumentNullException.ThrowIfNull(request);

        var trimmedName = (request.FullName ?? string.Empty).Trim();
        var normalizedPhone = string.IsNullOrWhiteSpace(request.Phone)
            ? null
            : NormalizePhoneKey(request.Phone);

        AuthRequestValidation.EnsureValid(new UpdateProfileRequestValidator(), new UpdateProfileRequest(trimmedName, normalizedPhone));

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            throw new UnauthorizedAccessException("Tài khoản không tồn tại hoặc đã bị vô hiệu hóa.");
        }

        var (_, tenantUser) = ResolveTenant(user, null);
        await EnsureAccountActiveAsync(user, tenantUser, cancellationToken);

        if (!string.IsNullOrWhiteSpace(normalizedPhone))
        {
            var duplicates = await _userRepository.FindAsync(
                u => u.Id != user.Id && !u.IsDeleted &&
                     (u.NormalizedPhone == normalizedPhone || u.Phone == normalizedPhone),
                cancellationToken);
            if (duplicates.Any())
            {
                throw new ArgumentException("PHONE_EXISTS: Số điện thoại này đã được sử dụng bởi một tài khoản khác.");
            }
        }

        user.FullName = trimmedName;
        if (!string.IsNullOrWhiteSpace(normalizedPhone))
        {
            user.Phone = normalizedPhone;
            user.NormalizedPhone = normalizedPhone;
        }

        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync(cancellationToken);

        var updated = await GetCurrentUserAsync(user.Id, cancellationToken);
        if (updated == null)
        {
            throw new UnauthorizedAccessException("Không thể tải lại thông tin tài khoản.");
        }

        return updated;
    }

    // =========================================================================
    // 5. QUÊN MẬT KHẨU (FORGOT / VERIFY OTP / RESET PASSWORD)
    // =========================================================================

    /// <summary>
    /// Bước 1 quên mật khẩu: tìm tài khoản, tạo mã OTP 6 số (lưu dạng hash, hạn 5 phút) và gửi qua Email.
    /// </summary>
    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email))
        {
            throw new ArgumentException("Vui lòng nhập địa chỉ email hợp lệ.");
        }

        var cleanInput = request.Email.Trim().ToLowerInvariant();
        var user = await _userRepository.GetByUsernameAsync(cleanInput, cancellationToken);
        if (user == null)
        {
            throw new KeyNotFoundException("Không tìm thấy tài khoản với thông tin đã cung cấp.");
        }

        var targetEmail = string.IsNullOrWhiteSpace(user.Email) ? cleanInput : user.Email;
        var otpCode = GenerateSixDigitOtp();

        await _otpStore.SetPasswordResetOtpAsync(new PasswordResetOtpState(
            UserId: user.Id,
            OtpHash: HashPasswordResetOtp(user.Id, otpCode),
            ExpiresAtUtc: DateTime.UtcNow.AddMinutes(5),
            FailedAttempts: 0), cancellationToken);

        if (_emailService != null)
        {
            await _emailService.SendPasswordResetOtpAsync(targetEmail, user.FullName, otpCode, cancellationToken);
        }
    }

    /// <summary>
    /// Bước 2 quên mật khẩu: kiểm tra mã OTP 6 số có đúng, còn hạn và chưa quá 5 lần nhập sai hay không.
    /// </summary>
    public async Task<bool> VerifyOtpAsync(VerifyOtpRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.OtpCode))
        {
            throw new ArgumentException("Email và mã OTP không được để trống.");
        }

        var cleanOtp = request.OtpCode.Trim();
        if (!Regex.IsMatch(cleanOtp, "^[0-9]{6}$"))
        {
            throw new ArgumentException("OTP_INVALID: Mã xác thực OTP phải gồm đúng 6 chữ số.");
        }

        var cleanInput = request.Email.Trim().ToLowerInvariant();
        var user = await _userRepository.GetByUsernameAsync(cleanInput, cancellationToken);
        if (user == null)
        {
            throw new KeyNotFoundException("Mã xác thực OTP không hợp lệ hoặc đã hết hạn.");
        }

        var otpEntry = await _otpStore.GetPasswordResetOtpAsync(user.Id, cancellationToken);
        if (otpEntry == null)
        {
            throw new ArgumentException("OTP_INVALID: Mã xác thực OTP không hợp lệ, đã hết hạn hoặc chưa được yêu cầu.");
        }

        if (otpEntry.ExpiresAtUtc < DateTime.UtcNow)
        {
            await _otpStore.RemovePasswordResetOtpAsync(user.Id, cancellationToken);
            throw new ArgumentException("OTP_EXPIRED: Mã OTP đã hết hạn sử dụng (quá 5 phút). Vui lòng yêu cầu mã mới.");
        }

        var expectedBytes = Encoding.UTF8.GetBytes(otpEntry.OtpHash.Trim());
        var actualBytes = Encoding.UTF8.GetBytes(HashPasswordResetOtp(user.Id, cleanOtp));
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            var failures = await _otpStore.IncrementPasswordResetOtpFailureOrRemoveAsync(user.Id, MaxOtpFailedAttempts, cancellationToken);
            if (failures >= MaxOtpFailedAttempts)
            {
                throw new ArgumentException("OTP_ATTEMPTS_EXCEEDED: Bạn đã nhập sai mã OTP quá 5 lần. Vui lòng yêu cầu gửi lại mã mới.");
            }

            var remaining = MaxOtpFailedAttempts - failures;
            throw new ArgumentException($"OTP_INVALID: Mã OTP không chính xác (còn {remaining} lần thử).");
        }

        return true;
    }

    /// <summary>
    /// Bước 3 quên mật khẩu: kiểm tra mật khẩu mới đủ mạnh + OTP hợp lệ, lưu mật khẩu mới và thu hồi toàn bộ phiên cũ.
    /// </summary>
    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.OtpCode) || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            throw new ArgumentException("Vui lòng điền đầy đủ email, mã OTP và mật khẩu mới.");
        }

        if (!IsStrongPassword(request.NewPassword))
        {
            throw new ArgumentException("WEAK_PASSWORD: Mật khẩu mới phải có tối thiểu 8 ký tự (tối đa 64 ký tự), gồm chữ hoa, chữ thường, số, ký tự đặc biệt và không có khoảng trắng.");
        }

        await VerifyOtpAsync(new VerifyOtpRequest(request.Email, request.OtpCode), cancellationToken);

        var cleanInput = request.Email.Trim().ToLowerInvariant();
        var user = await _userRepository.GetByUsernameAsync(cleanInput, cancellationToken);
        if (user == null)
        {
            throw new KeyNotFoundException("Mã xác thực OTP không hợp lệ hoặc đã hết hạn.");
        }

        user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.RefreshToken = null;
        user.RefreshTokenExpiryTime = null;
        await _otpStore.RemovePasswordResetOtpAsync(user.Id, cancellationToken);

        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync(cancellationToken);
    }

    // =========================================================================
    // 6. JWT & HASH HELPERS (PUBLIC)
    // =========================================================================

    /// <summary>
    /// Tạo chuỗi JWT ký bằng HMAC-SHA256 chứa đầy đủ claim định danh (userId, role, tenant_id, branch_id, security_stamp).
    /// </summary>
    public string GenerateJwtToken(
        string userId,
        string username,
        string email,
        string role,
        string tenantId,
        bool isAdmin,
        DateTime expiresAt,
        Guid? branchId = null,
        string? securityStamp = null,
        string? fullName = null)
    {
        var secretKey = _configuration?["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(secretKey) || Encoding.UTF8.GetByteCount(secretKey) < 32)
        {
            throw new InvalidOperationException("Jwt:Key phải được cấu hình bằng bí mật dài ít nhất 32 byte.");
        }

        var isValidRole = role == UserRoleNames.Admin || role == UserRoleNames.StoreOwner || role == UserRoleNames.Staff;
        var isAdminFlagValid = isAdmin == (role == UserRoleNames.Admin);
        var isTenantValid = isAdmin || !string.IsNullOrWhiteSpace(tenantId);

        if (!isValidRole || !isAdminFlagValid || !isTenantValid || string.IsNullOrWhiteSpace(securityStamp))
        {
            throw new InvalidOperationException("Không thể phát token với ngữ cảnh xác thực không hợp lệ.");
        }

        var issuer = _configuration?["Jwt:Issuer"] ?? "MTGRMS_API";
        var audience = _configuration?["Jwt:Audience"] ?? "MTGRMS_CLIENT";

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.Email, email),
            new Claim("role", role),
            new Claim("is_admin", isAdmin ? "true" : "false"),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim("security_stamp", securityStamp),
            new Claim(ClaimTypes.Role, role)
        };

        if (!string.IsNullOrWhiteSpace(fullName))
        {
            claims.Add(new Claim("fullName", fullName.Trim()));
        }

        if (!isAdmin && !string.IsNullOrWhiteSpace(tenantId))
        {
            claims.Add(new Claim("tenant_id", tenantId));
        }

        if (branchId.HasValue)
        {
            claims.Add(new Claim("branch_id", branchId.Value.ToString()));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// Băm mã OTP khôi phục mật khẩu bằng SHA-256 gắn salt theo userId thành chuỗi Base64Url 20 ký tự.
    /// </summary>
    public static string HashPasswordResetOtp(string userId, string otp)
    {
        // 15-byte (120-bit) salted SHA-256 digest encoded as 20-char Base64Url
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"pwd-reset:{userId}:{otp.Trim()}"));
        return Convert.ToBase64String(digest.AsSpan(0, 15))
            .Replace('+', '-')
            .Replace('/', '_');
    }

    // =========================================================================
    // 7. PRIVATE HELPERS
    // =========================================================================

    /// <summary>
    /// Cấp phiên đăng nhập mới và cập nhật thời điểm đăng nhập gần nhất (LastLoginAt).
    /// </summary>
    private Task<LoginResponse> IssueLoginSessionAsync(User user, string? tenantCode, CancellationToken cancellationToken)
        => IssueSessionInternalAsync(user, tenantCode, updateLastLogin: true, cancellationToken);

    /// <summary>
    /// Xác thực trạng thái tài khoản/tenant/role/chi nhánh, tạo JWT + xoay RefreshToken mới và lưu xuống DB.
    /// </summary>
    private async Task<LoginResponse> IssueSessionInternalAsync(
        User user,
        string? tenantCode,
        bool updateLastLogin,
        CancellationToken cancellationToken)
    {
        var (tenantId, tenantUser) = ResolveTenant(user, tenantCode);
        await EnsureAccountActiveAsync(user, tenantUser, cancellationToken);

        var userRole = ResolveUserRole(user, tenantUser);
        var role = userRole.ToStringRole();
        var isAdmin = userRole == UserRole.Admin;
        var branchId = await ResolveBranchAsync(user, userRole, tenantId, cancellationToken);

        var userInfo = BuildUserInfo(user, role, branchId, tenantId, isAdmin);
        var expiresAt = GetJwtExpiresAt();

        if (string.IsNullOrWhiteSpace(user.SecurityStamp))
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        var refreshToken = GenerateRefreshToken();
        user.RefreshToken = HashRefreshToken(refreshToken);
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);
        if (updateLastLogin)
        {
            user.LastLoginAt = DateTime.UtcNow;
        }

        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync(cancellationToken);

        var accessToken = GenerateJwtToken(
            user.Id, user.Username, userInfo.Email, role,
            tenantId, isAdmin, expiresAt, branchId, user.SecurityStamp, user.FullName);

        return new LoginResponse(
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            ExpiresAt: expiresAt,
            User: userInfo,
            RefreshExpiresAt: user.RefreshTokenExpiryTime);
    }

    /// <summary>
    /// Tạo DTO UserInfo chuẩn hóa từ thực thể User và thông tin vai trò, chi nhánh, cửa hàng.
    /// </summary>
    private static UserInfo BuildUserInfo(User user, string role, Guid? branchId, string tenantId, bool isAdmin)
    {
        var fullName = string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName;
        var email = string.IsNullOrWhiteSpace(user.Email) ? $"{user.Username}@mtgrms.vn" : user.Email;

        return new UserInfo(
            Id: user.Id,
            Username: user.Username,
            FullName: fullName,
            Email: email,
            RoleName: role,
            BranchId: branchId,
            TenantId: tenantId,
            IsAdmin: isAdmin,
            IsTwoFactorEnabled: user.IsTwoFactorEnabled,
            Phone: user.Phone);
    }

    /// <summary>
    /// Kiểm tra mật khẩu bằng PBKDF2 (có hỗ trợ fallback SHA256/plaintext cũ và tự động nâng cấp hash lên PBKDF2).
    /// </summary>
    private async Task VerifyPasswordAsync(User user, string requestPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(user.PasswordHash))
        {
            throw new UnauthorizedAccessException("Tài khoản hoặc mật khẩu không chính xác.");
        }

        var isPasswordValid = _passwordHasher.VerifyPassword(user.PasswordHash, requestPassword, out var rehashNeeded);

        // Fallback 1: mật khẩu cũ lưu dạng SHA256
        if (!isPasswordValid)
        {
            var hashedInput = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestPassword))).ToLowerInvariant();
            if (string.Equals(user.PasswordHash, hashedInput, StringComparison.OrdinalIgnoreCase))
            {
                isPasswordValid = true;
                rehashNeeded = true;
            }
        }

        // Fallback 2: mật khẩu cũ lưu dạng plaintext
        if (!isPasswordValid && string.Equals(user.PasswordHash, requestPassword, StringComparison.Ordinal))
        {
            isPasswordValid = true;
            rehashNeeded = true;
        }

        if (!isPasswordValid)
        {
            throw new UnauthorizedAccessException("Tài khoản hoặc mật khẩu không chính xác.");
        }

        // Tự động nâng cấp mật khẩu cũ lên PBKDF2
        if (rehashNeeded)
        {
            user.PasswordHash = _passwordHasher.HashPassword(requestPassword);
            _userRepository.Update(user);
            await _userRepository.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Chặn đăng nhập nếu tài khoản User, liên kết TenantUser hoặc hồ sơ Employee đã bị khóa/ngừng hoạt động.
    /// </summary>
    private async Task EnsureAccountActiveAsync(User user, TenantUser? tenantUser, CancellationToken cancellationToken)
    {
        if (!user.IsActive || (tenantUser != null && !tenantUser.IsActive))
        {
            throw new UnauthorizedAccessException("Tài khoản của bạn đã bị khóa hoặc ngừng hoạt động. Vui lòng liên hệ quản lý.");
        }

        if (_employeeRepository != null)
        {
            var linkedEmployee = await _employeeRepository.GetByUserIdAsync(user.Id, cancellationToken);
            if (linkedEmployee != null && linkedEmployee.Status == EmployeeStatus.Inactive)
            {
                throw new UnauthorizedAccessException("Tài khoản đã bị khóa do nhân viên đã ngừng làm việc. Vui lòng liên hệ quản lý.");
            }
        }
    }

    /// <summary>
    /// Lấy chi nhánh đang phân công cho nhân viên (STAFF); ném lỗi nếu nhân viên chưa có chi nhánh hợp lệ.
    /// </summary>
    private async Task<Guid?> ResolveBranchAsync(User user, UserRole role, string tenantId, CancellationToken cancellationToken)
    {
        if (role != UserRole.Staff)
        {
            return null;
        }

        var branch = await _userRepository.GetEmployeeBranchIdAsync(user.Id, tenantId, cancellationToken);
        if (!branch.HasValue || branch == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Nhân viên chưa có chi nhánh phân công hợp lệ.");
        }

        return branch;
    }

    /// <summary>
    /// Xác định cửa hàng (Tenant) hợp lệ của tài khoản (Admin không thuộc tenant; user thường phải có đúng 1 tenant active).
    /// </summary>
    private static (string TenantId, TenantUser? TenantUser) ResolveTenant(User user, string? tenantCode)
    {
        if (user.IsAdmin)
        {
            return (string.Empty, null);
        }

        var memberships = user.TenantUsers?
            .Where(tu => tu.IsActive && !string.IsNullOrWhiteSpace(tu.TenantId))
            .ToList();

        if (memberships == null || memberships.Count != 1)
        {
            throw new UnauthorizedAccessException("Tài khoản không có tenant hợp lệ.");
        }

        if (!string.IsNullOrWhiteSpace(tenantCode) && tenantCode != memberships[0].TenantId)
        {
            throw new UnauthorizedAccessException("Tài khoản không có tenant hợp lệ.");
        }

        return (memberships[0].TenantId, memberships[0]);
    }

    /// <summary>
    /// Quy đổi vai trò người dùng (Admin, StoreOwner, Staff) từ cờ IsAdmin hoặc cột TenantUser.Role.
    /// </summary>
    private static UserRole ResolveUserRole(User user, TenantUser? tenantUser)
    {
        if (user.IsAdmin)
        {
            return UserRole.Admin;
        }

        try
        {
            var role = LegacyRoleReader.ReadStoredRole(tenantUser?.Role);
            if (role == UserRole.Admin)
            {
                throw new UnauthorizedAccessException("Role tenant không hợp lệ.");
            }
            return role;
        }
        catch (ArgumentException)
        {
            throw new UnauthorizedAccessException("Role tenant không hợp lệ.");
        }
    }

    /// <summary>
    /// Kiểm tra OTP đăng ký (tồn tại, hạn 5 phút, khớp email/intent/fingerprint, đúng mã) và giữ chỗ chống đăng ký trùng.
    /// </summary>
    private async Task<(string ChallengeId, string IdempotencyKey)> ValidateAndReserveRegistrationOtpAsync(
        RegisterTenantRequest request,
        string userEmail,
        string normalizedPhone,
        CancellationToken cancellationToken)
    {
        var challenge = await _otpStore.GetAsync(request.ChallengeId, userEmail, cancellationToken);
        if (challenge == null)
        {
            throw new ArgumentException("OTP_REQUIRED: Mã xác thực OTP không tồn tại hoặc đã hết hạn. Vui lòng bấm gửi lại mã.");
        }

        var utcNow = DateTime.UtcNow;
        if (challenge.ExpiresAtUtc <= utcNow)
        {
            await _otpStore.RemoveAsync(challenge.ChallengeId, cancellationToken);
            throw new ArgumentException("OTP_EXPIRED: Mã xác thực OTP đã hết hạn (quá 5 phút). Vui lòng yêu cầu gửi lại mã mới.");
        }

        if (!string.Equals(challenge.NormalizedEmail, userEmail, StringComparison.Ordinal))
        {
            throw new ArgumentException("OTP_EMAIL_MISMATCH: Email đăng ký không khớp với yêu cầu OTP ban đầu.");
        }

        var expectedIntent = request.StartTrial ? "TRIAL" : "NO_PLAN";
        if (!string.Equals(challenge.Intent, "ANY", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(challenge.Intent, expectedIntent, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("OTP_INTENT_MISMATCH: Mã OTP không khớp với luồng đăng ký hiện tại. Vui lòng yêu cầu gửi lại mã mới.");
        }

        var expectedFingerprint = ComputeRegistrationFingerprint(userEmail, normalizedPhone, request.StoreName);
        if (!string.IsNullOrWhiteSpace(challenge.RequestFingerprint) &&
            !string.Equals(challenge.RequestFingerprint, expectedFingerprint, StringComparison.Ordinal))
        {
            throw new ArgumentException("OTP_FINGERPRINT_MISMATCH: Thông tin đăng ký đã thay đổi sau khi gửi OTP. Vui lòng yêu cầu gửi lại mã mới.");
        }

        if (string.IsNullOrWhiteSpace(request.OtpCode))
        {
            throw new ArgumentException("Vui lòng nhập mã OTP.");
        }

        await VerifyChallengeOtpHashAsync(challenge, request.OtpCode, cancellationToken);

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"reg_{Guid.NewGuid():N}"
            : request.IdempotencyKey.Trim();

        var reserved = await _otpStore.TryReserveAsync(challenge.ChallengeId, idempotencyKey, utcNow, cancellationToken);
        if (!reserved)
        {
            throw new InvalidOperationException("OTP_ALREADY_USED: Mã xác thực OTP đang được xử lý hoặc đã được sử dụng.");
        }

        return (challenge.ChallengeId, idempotencyKey);
    }

    /// <summary>
    /// So sánh hash OTP đăng ký theo thời gian hằng (FixedTimeEquals) và đếm số lần nhập sai (quá 5 lần tự hủy).
    /// </summary>
    private async Task VerifyChallengeOtpHashAsync(RegistrationOtpState entry, string otpCode, CancellationToken cancellationToken)
    {
        var actualHash = Convert.FromHexString(entry.OtpHash);
        var candidateHash = Convert.FromHexString(HashChallengeOtp(entry.ChallengeId, otpCode.Trim()));

        if (!CryptographicOperations.FixedTimeEquals(actualHash, candidateHash))
        {
            var nextFailures = await _otpStore.IncrementFailureOrRemoveAsync(entry.ChallengeId, MaxOtpFailedAttempts, cancellationToken);
            if (nextFailures >= MaxOtpFailedAttempts)
            {
                throw new ArgumentException("OTP_ATTEMPTS_EXCEEDED: Bạn đã nhập sai mã OTP quá 5 lần. Vui lòng yêu cầu gửi lại mã mới.");
            }

            var remaining = MaxOtpFailedAttempts - nextFailures;
            throw new ArgumentException($"OTP_INVALID: Mã xác thực Email OTP không chính xác (còn {remaining} lần thử).");
        }
    }

    /// <summary>
    /// Lấy số ngày dùng thử (1–30 ngày) từ cấu hình nền tảng PlatformSetting (mặc định 3 ngày).
    /// </summary>
    private async Task<int> ResolveTrialDaysAsync(CancellationToken cancellationToken)
    {
        if (_platformSettingService == null)
        {
            return 3;
        }

        try
        {
            var settings = await _platformSettingService.GetSettingsAsync(cancellationToken);
            return Math.Clamp(settings.TrialDays, 1, 30);
        }
        catch
        {
            return 3;
        }
    }

    /// <summary>
    /// Tính thời điểm hết hạn của AccessToken từ cấu hình Jwt:ExpiresMinutes (mặc định 15 phút).
    /// </summary>
    private DateTime GetJwtExpiresAt()
    {
        var rawMinutes = _configuration?["Jwt:ExpiresMinutes"];
        if (int.TryParse(rawMinutes, out var parsedMinutes) && parsedMinutes > 0)
        {
            return DateTime.UtcNow.AddMinutes(parsedMinutes);
        }

        return DateTime.UtcNow.AddMinutes(15);
    }

    /// <summary>
    /// Kiểm tra cấu hình ASPNETCORE_ENVIRONMENT có đang ở môi trường Development không.
    /// </summary>
    private bool IsConfigDevelopment()
        => string.Equals(_configuration?["ASPNETCORE_ENVIRONMENT"], "Development", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Kiểm tra cả cấu hình lẫn biến môi trường hệ thống xem có đang chạy ở Development không.
    /// </summary>
    private bool IsDevelopmentEnvironment()
    {
        var configEnv = _configuration?["ASPNETCORE_ENVIRONMENT"] ?? _configuration?["Environment"];
        if (!string.IsNullOrWhiteSpace(configEnv))
        {
            return string.Equals(configEnv, "Development", StringComparison.OrdinalIgnoreCase);
        }

        var processEnv = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        return string.Equals(processEnv, "Development", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Sinh ngẫu nhiên mã OTP gồm 6 chữ số bảo mật bằng RandomNumberGenerator.
    /// </summary>
    private static string GenerateSixDigitOtp()
        => RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    /// <summary>
    /// Sinh chuỗi RefreshToken ngẫu nhiên 32 byte có tiền tố mt_refresh_.
    /// </summary>
    private static string GenerateRefreshToken()
        => "mt_refresh_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Băm RefreshToken bằng SHA-256 (tiền tố sha256:) trước khi lưu hoặc tra cứu trong DB.
    /// </summary>
    private static string HashRefreshToken(string token)
        => "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Băm mã OTP đăng ký theo định dạng challengeId:otp bằng SHA-256.
    /// </summary>
    private static string HashChallengeOtp(string challengeId, string otp)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{challengeId}:{otp}")));

    /// <summary>
    /// Kiểm tra mật khẩu mạnh (8–64 ký tự, gồm chữ hoa, chữ thường, số, ký tự đặc biệt và không có khoảng trắng).
    /// </summary>
    private static bool IsStrongPassword(string password)
    {
        if (password.Length < 8 || password.Length > 64) return false;
        if (password.Any(char.IsWhiteSpace)) return false;
        if (!Regex.IsMatch(password, "[A-Z]")) return false;
        if (!Regex.IsMatch(password, "[a-z]")) return false;
        if (!Regex.IsMatch(password, "[0-9]")) return false;
        if (!Regex.IsMatch(password, "[^A-Za-z0-9]")) return false;
        return true;
    }

    /// <summary>
    /// Kiểm tra định dạng email hợp lệ và độ dài tối đa 100 ký tự.
    /// </summary>
    private static bool TryValidateEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 100)
        {
            return false;
        }

        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase) && email.Contains('.');
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Chuyển tên cửa hàng tiếng Việt có dấu thành chuỗi slug không dấu (chữ thường, số, dấu gạch ngang).
    /// </summary>
    private static string BuildCleanSlug(string storeName)
    {
        var normalized = storeName.Trim().ToLowerInvariant()
            .Replace('đ', 'd')
            .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        var slug = Regex.Replace(sb.ToString(), @"[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "tiemmoi" : slug;
    }

    /// <summary>
    /// Cắt ngắn slug theo độ dài tối đa và bỏ dấu gạch ngang thừa ở cuối (mặc định "tiemmoi" nếu rỗng).
    /// </summary>
    private static string TruncateSlug(string slug, int maxLength)
    {
        var result = slug.Length > maxLength ? slug[..maxLength].TrimEnd('-') : slug;
        return string.IsNullOrEmpty(result) ? "tiemmoi" : result;
    }

    /// <summary>
    /// Tạo dấu vân tay SHA-256 từ email|phone|storeName để chặn việc sửa thông tin sau khi đã nhận OTP.
    /// </summary>
    private static string ComputeRegistrationFingerprint(string normalizedEmail, string normalizedPhone, string? storeName)
    {
        var normalizedStore = (storeName ?? string.Empty).Trim().ToLowerInvariant();
        var raw = string.IsNullOrWhiteSpace(normalizedPhone)
            ? normalizedEmail
            : $"{normalizedEmail}|{normalizedPhone}|{normalizedStore}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    /// <summary>
    /// Chuẩn hóa số điện thoại về dạng chỉ gồm chữ số và đổi đầu 84... thành 0....
    /// </summary>
    private static string NormalizePhoneKey(string rawPhone)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
        {
            return string.Empty;
        }

        var digits = Regex.Replace(rawPhone.Trim(), @"[^\d]", "");
        if (digits.StartsWith("84") && digits.Length >= 10)
        {
            return "0" + digits[2..];
        }

        return digits;
    }

    /// <summary>
    /// Che bớt phần tên email trước dấu @ (ví dụ ng***a@gmail.com) để hiển thị an toàn ra giao diện.
    /// </summary>
    private static string MaskEmailDisplay(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var clean = email.Trim();
        var atIndex = clean.IndexOf('@');
        if (atIndex <= 1)
        {
            return clean;
        }

        var local = clean[..atIndex];
        var domain = clean[atIndex..];
        if (local.Length <= 2)
        {
            return $"{local[0]}***{domain}";
        }

dEmail, string normalizedPhone, string? storeName)
    {
        var normalizedStore = (storeName ?? string.Empty).Trim().ToLowerInvariant();
        var raw = string.IsNullOrWhiteSpace(normalizedPhone)
            ? normalizedEmail
            : $"{normalizedEmail}|{normalizedPhone}|{normalizedStore}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private static string NormalizePhoneKey(string rawPhone)
    {
        if (string.IsNullOrWhiteSpace(rawPhone)) return string.Empty;
        var digits = Regex.Replace(rawPhone.Trim(), @"[^\d]", "");
        if (digits.StartsWith("84") && digits.Length >= 10)
        {
            return "0" + digits[2..];
        }
        return digits;
    }

    private static string MaskEmailDisplay(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return string.Empty;
        var clean = email.Trim();
        var atIndex = clean.IndexOf('@');
        if (atIndex <= 1) return clean;
        var local = clean[..atIndex];
        var domain = clean[atIndex..];
        if (local.Length <= 2)
        {
            return $"{local[0]}***{domain}";
        }
        return $"{local[..2]}***{local[^1]}{domain}";
    }
}
