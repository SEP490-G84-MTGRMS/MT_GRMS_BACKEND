using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MT_GRMS.Api.Controllers;
using MT_GRMS.Application.Auth;
using MT_GRMS.Api.Filters;
using MT_GRMS.Application.Auth.Dtos;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;

namespace MT_GRMS.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : BaseApiController
{
    private static readonly ConcurrentDictionary<string, Queue<DateTime>> OtpIpRateLimits = new();
    private const int MaxOtpSendPerIp = 15;
    private static readonly TimeSpan OtpIpWindow = TimeSpan.FromMinutes(10);

    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    /// <summary>
    /// Đăng nhập hệ thống & cấp AccessToken + RefreshToken qua HttpOnly Cookie
    /// </summary>
    [HttpPost("login")]
    [ProducesResponseType(typeof(ApiResponse<SendLoginOtpResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.UsernameOrEmail) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Tài khoản và mật khẩu không được để trống.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var result = await _authService.SendLoginOtpAsync(request, cancellationToken);
            if (result.Session is not null)
            {
                SetAuthCookies(result.Session.AccessToken, result.Session.RefreshToken, result.Session.ExpiresAt, result.Session.RefreshExpiresAt);
                await LogUserSessionAsync(result.Session.User, "AUTH_LOGIN", "Đăng nhập hệ thống", cancellationToken);
            }
            return Ok(ApiResponse<SendLoginOtpResponse>.Ok(result, result.Message, StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, StatusCodes.Status400BadRequest));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EMAIL_UNAVAILABLE", ex.Message, StatusCodes.Status503ServiceUnavailable));
        }
    }

    /// <summary>
    /// Bước 1 Đăng nhập 2FA: Kiểm tra tài khoản/mật khẩu và gửi mã OTP 6 chữ số qua Email
    /// </summary>
    [HttpPost("login/send-otp")]
    [ProducesResponseType(typeof(ApiResponse<SendLoginOtpResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SendLoginOtp([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.UsernameOrEmail) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Tài khoản và mật khẩu không được để trống.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var result = await _authService.SendLoginOtpAsync(request, cancellationToken);
            if (result.Session is not null)
            {
                SetAuthCookies(result.Session.AccessToken, result.Session.RefreshToken, result.Session.ExpiresAt, result.Session.RefreshExpiresAt);
                await LogUserSessionAsync(result.Session.User, "AUTH_LOGIN", "Đăng nhập hệ thống", cancellationToken);
            }
            return Ok(ApiResponse<SendLoginOtpResponse>.Ok(result, result.Message, StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, StatusCodes.Status400BadRequest));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse<object>.Fail("EMAIL_UNAVAILABLE", ex.Message, StatusCodes.Status503ServiceUnavailable));
        }
    }

    /// <summary>
    /// Bước 2 Đăng nhập 2FA: Xác thực mã Email OTP 6 chữ số và cấp phát phiên đăng nhập (HttpOnly Cookie)
    /// </summary>
    [HttpPost("login/verify-otp")]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyLoginOtp([FromBody] VerifyLoginOtpRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.TempToken) || string.IsNullOrWhiteSpace(request.OtpCode))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Phiên xác thực và mã OTP không được để trống.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var result = await _authService.VerifyLoginOtpAsync(request, cancellationToken);
            SetAuthCookies(result.AccessToken, result.RefreshToken, result.ExpiresAt, result.RefreshExpiresAt);
            await LogUserSessionAsync(result.User, "AUTH_LOGIN", "Đăng nhập hệ thống (xác thực 2FA)", cancellationToken);
            return Ok(ApiResponse<UserInfo>.Ok(result.User, "Xác thực OTP và đăng nhập thành công.", StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// Kiểm tra trùng email/số điện thoại và gửi mã xác thực Email OTP kích hoạt đăng ký cửa hàng
    /// </summary>
    [HttpPost("register/send-otp")]
    [ProducesResponseType(typeof(ApiResponse<SendRegistrationOtpResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendRegistrationOtp([FromBody] SendRegistrationOtpRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email))
        {
            return ProblemResult(StatusCodes.Status400BadRequest, "EMAIL_REQUIRED", "Thiếu địa chỉ email", "Vui lòng nhập địa chỉ email hợp lệ để nhận mã xác thực OTP.");
        }

        var remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();
        if (!string.IsNullOrWhiteSpace(remoteIp) && IsIpRateLimited(remoteIp))
        {
            return ProblemResult(StatusCodes.Status429TooManyRequests, "RATE_LIMIT_EXCEEDED", "Vượt quá giới hạn yêu cầu", "Bạn đã yêu cầu gửi mã OTP quá nhiều lần từ địa chỉ này. Vui lòng thử lại sau ít phút.");
        }

        try
        {
            var result = await _authService.SendRegistrationOtpAsync(request, cancellationToken);
            return Ok(ApiResponse<SendRegistrationOtpResponse>.Ok(result, result.Message, StatusCodes.Status200OK));
        }
        catch (ArgumentException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "BAD_REQUEST");
            return ProblemResult(StatusCodes.Status400BadRequest, code, "Yêu cầu OTP không hợp lệ", msg);
        }
        catch (InvalidOperationException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "EMAIL_UNAVAILABLE");
            var status = code == "RATE_LIMIT_EXCEEDED"
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable;
            return ProblemResult(status, code, "Không thể gửi mã OTP", msg);
        }
    }

    /// <summary>
    /// Đăng ký tài khoản chủ cửa hàng và khởi tạo gian hàng mới
    /// </summary>
    [HttpPost("register")]
    [RequireIdempotency(useProblemDetails: true)]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register([FromBody] RegisterTenantRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Phone) || string.IsNullOrWhiteSpace(request.Password))
        {
            return ProblemResult(StatusCodes.Status400BadRequest, "BAD_REQUEST", "Thiếu thông tin đăng ký", "Vui lòng nhập đầy đủ họ tên, số điện thoại và mật khẩu.");
        }

        try
        {
            var result = await _authService.RegisterTenantAsync(request, cancellationToken);
            SetAuthCookies(result.AccessToken, result.RefreshToken, result.ExpiresAt, result.RefreshExpiresAt);
            return Ok(ApiResponse<UserInfo>.Ok(result.User, "Đăng ký tài khoản và cửa hàng thành công.", StatusCodes.Status200OK));
        }
        catch (ArgumentException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "BAD_REQUEST");
            return ProblemResult(StatusCodes.Status400BadRequest, code, "Đăng ký không hợp lệ", msg);
        }
        catch (InvalidOperationException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "CONFLICT");
            return ProblemResult(StatusCodes.Status409Conflict, code, "Xung đột xác thực OTP", msg);
        }
    }

    /// <summary>
    /// Cấp mới AccessToken thông qua RefreshToken Cookie (Token Rotation)
    /// </summary>
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        // 1. Ưu tiên đọc RefreshToken từ HttpOnly Cookie
        string? refreshToken = null;
        try
        {
            refreshToken = Request?.Cookies?["refresh_token"];
        }
        catch { }

        if (string.IsNullOrWhiteSpace(refreshToken) && request != null)
        {
            refreshToken = request.RefreshToken;
        }

        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            DeleteAuthCookies();
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "RefreshToken không tồn tại hoặc đã hết hạn.", StatusCodes.Status401Unauthorized));
        }

        try
        {
            var result = await _authService.RefreshTokenAsync(new RefreshTokenRequest(refreshToken), cancellationToken);
            SetAuthCookies(result.AccessToken, result.RefreshToken, result.ExpiresAt, result.RefreshExpiresAt);
            return Ok(ApiResponse<UserInfo>.Ok(result.User, "Làm mới phiên thành công.", StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            DeleteAuthCookies();
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// Lấy thông tin tài khoản người dùng hiện tại từ HttpOnly Cookie
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
    {
        var userId = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                     ?? User?.FindFirst("sub")?.Value
                     ?? User?.FindFirst("userId")?.Value;

        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Chưa xác thực danh tính.", StatusCodes.Status401Unauthorized));
        }

        var user = await _authService.GetCurrentUserAsync(userId, cancellationToken);
        if (user == null)
        {
            DeleteAuthCookies();
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Người dùng không tồn tại hoặc đã bị vô hiệu hóa.", StatusCodes.Status401Unauthorized));
        }

        return Ok(ApiResponse<UserInfo>.Ok(user, "Lấy thông tin người dùng thành công.", StatusCodes.Status200OK));
    }

    /// <summary>
    /// Cập nhật thông tin hồ sơ cá nhân của tài khoản đang đăng nhập (Họ tên & Số điện thoại)
    /// </summary>
    [HttpPut("me/profile")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest? request, CancellationToken cancellationToken)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? User?.FindFirstValue("sub")
                     ?? User?.FindFirstValue("userId");
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Chưa xác thực danh tính.", StatusCodes.Status401Unauthorized));
        }

        if (request == null || string.IsNullOrWhiteSpace(request.FullName))
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_FULL_NAME", "Vui lòng nhập họ và tên hiển thị.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var updated = await _authService.UpdateProfileAsync(userId, request, cancellationToken);
            await LogUserSessionAsync(updated, "AUTH_PROFILE_UPDATED", $"Cập nhật hồ sơ cá nhân ({updated.FullName})", cancellationToken);
            return Ok(ApiResponse<UserInfo>.Ok(updated, "Cập nhật thông tin cá nhân thành công.", StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "BAD_REQUEST");
            return BadRequest(ApiResponse<object>.Fail(code, msg, StatusCodes.Status400BadRequest));
        }
    }

    [HttpGet("me/2fa")]
    [Authorize]
    public async Task<IActionResult> GetTwoFactorStatus(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId)) return Unauthorized();
        var result = await _authService.GetTwoFactorStatusAsync(userId, cancellationToken);
        return Ok(ApiResponse<TwoFactorStatusResponse>.Ok(result, "Lấy trạng thái xác thực 2 lớp thành công.", 200));
    }

    [HttpPost("me/2fa/challenge")]
    [Authorize]
    public async Task<IActionResult> CreateTwoFactorChallenge([FromBody] TwoFactorChallengeRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId)) return Unauthorized();
        try
        {
            var result = await _authService.CreateTwoFactorChallengeAsync(userId, request, cancellationToken);
            return Ok(ApiResponse<TwoFactorChallengeResponse>.Ok(result, "Đã gửi mã xác thực tới email của bạn.", 200));
        }
        catch (ArgumentException ex) { return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, 400)); }
        catch (InvalidOperationException ex) { return StatusCode(503, ApiResponse<object>.Fail("EMAIL_UNAVAILABLE", ex.Message, 503)); }
    }

    [HttpPost("me/2fa/confirm")]
    [Authorize]
    public async Task<IActionResult> ConfirmTwoFactorChallenge([FromBody] TwoFactorConfirmRequest request, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId)) return Unauthorized();
        try
        {
            var result = await _authService.ConfirmTwoFactorChallengeAsync(userId, request, cancellationToken);
            return Ok(ApiResponse<TwoFactorStatusResponse>.Ok(result, "Đã cập nhật xác thực 2 lớp.", 200));
        }
        catch (UnauthorizedAccessException ex) { return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, 401)); }
        catch (ArgumentException ex) { return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, 400)); }
    }

    /// <summary>
    /// Đổi mật khẩu tài khoản đang đăng nhập, xoay SecurityStamp thu hồi các thiết bị khác và cấp lại HttpOnly cookies cho phiên hiện tại
    /// </summary>
    [HttpPost("me/change-password")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserInfo>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest? request, CancellationToken cancellationToken)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? User?.FindFirstValue("sub")
                     ?? User?.FindFirstValue("userId");
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", "Chưa xác thực danh tính.", StatusCodes.Status401Unauthorized));
        }

        if (request == null || string.IsNullOrWhiteSpace(request.CurrentPassword) || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Vui lòng nhập đầy đủ mật khẩu hiện tại và mật khẩu mới.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var session = await _authService.ChangePasswordAsync(userId, request, cancellationToken);
            SetAuthCookies(session.AccessToken, session.RefreshToken, session.ExpiresAt, session.RefreshExpiresAt);
            await LogUserSessionAsync(session.User, "AUTH_PASSWORD_CHANGED", "Đổi mật khẩu tài khoản", cancellationToken);
            return Ok(ApiResponse<UserInfo>.Ok(
                session.User,
                "Đổi mật khẩu thành công. Các phiên đăng nhập cũ trên thiết bị khác đã được thu hồi.",
                StatusCodes.Status200OK));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(ApiResponse<object>.Fail("UNAUTHORIZED", ex.Message, StatusCodes.Status401Unauthorized));
        }
        catch (ArgumentException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "BAD_REQUEST");
            return BadRequest(ApiResponse<object>.Fail(code, msg, StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// Đăng xuất khỏi hệ thống & xóa HttpOnly Cookies
    /// </summary>
    [HttpPost("logout")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken = default)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.FindFirstValue("sub") ?? string.Empty;
        var role = User?.FindFirstValue(ClaimTypes.Role) ?? User?.FindFirstValue("role");
        var tenantId = User?.FindFirstValue("tenant_id");
        await _authService.RevokeRefreshTokenAsync(userId, cancellationToken, Request?.Cookies["refresh_token"]);

        if (!string.IsNullOrWhiteSpace(userId))
        {
            await TryAuditAsync(new AuditLogEntry(
                Module: AuditModules.Auth,
                ActionType: "AUTH_LOGOUT",
                TargetEntity: "User",
                TargetId: userId,
                Description: "Đăng xuất khỏi hệ thống",
                Scope: string.IsNullOrWhiteSpace(tenantId) ? AuditScopes.Platform : AuditScopes.Tenant,
                TenantIdOverride: tenantId,
                ActorIdOverride: userId,
                ActorNameOverride: User?.Identity?.Name,
                ActorRoleOverride: role), cancellationToken);
        }

        DeleteAuthCookies();
        return Ok(ApiResponse<object>.Ok(new { success = true }, "Đăng xuất thành công.", StatusCodes.Status200OK));
    }

    private Task LogUserSessionAsync(UserInfo user, string actionType, string description, CancellationToken cancellationToken)
    {
        var isPlatformAdmin = user.IsAdmin || string.IsNullOrWhiteSpace(user.TenantId);
        Guid? branchId = user.BranchId.HasValue && user.BranchId.Value != Guid.Empty ? user.BranchId : null;
        return TryAuditAsync(new AuditLogEntry(
            Module: AuditModules.Auth,
            ActionType: actionType,
            TargetEntity: "User",
            TargetId: user.Id,
            Description: description,
            BranchId: branchId,
            Scope: isPlatformAdmin ? AuditScopes.Platform : AuditScopes.Tenant,
            NewValues: new { user.Username, user.FullName, user.Role, user.BranchId },
            TenantIdOverride: user.TenantId,
            ActorIdOverride: user.Id,
            ActorNameOverride: user.FullName,
            ActorRoleOverride: user.Role), cancellationToken);
    }

    private void SetAuthCookies(string accessToken, string refreshToken, DateTime expiresAt, DateTime? refreshExpiresAt = null)
    {
        if (Response?.Cookies == null) return;
        var isHttps = Request?.IsHttps ?? false;

        var accessCookieOptions = new CookieOptions
        {
            HttpOnly = true,
            Secure = isHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true
        };
        Response.Cookies.Append("access_token", accessToken, accessCookieOptions);

        // Remove the legacy narrow-path cookie before issuing the shared API cookie.
        Response.Cookies.Delete("refresh_token", new CookieOptions { Path = "/api/auth" });
        var refreshCookieOptions = new CookieOptions
        {
            HttpOnly = true,
            Secure = isHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/api",
            Expires = refreshExpiresAt ?? DateTime.UtcNow.AddDays(7),
            IsEssential = true
        };
        Response.Cookies.Append("refresh_token", refreshToken, refreshCookieOptions);
    }

    private void DeleteAuthCookies()
    {
        if (Response?.Cookies == null) return;
        Response.Cookies.Delete("access_token", new CookieOptions { Path = "/" });
        Response.Cookies.Delete("refresh_token", new CookieOptions { Path = "/api/auth" });
        Response.Cookies.Delete("refresh_token", new CookieOptions { Path = "/api" });
    }

    private const string NeutralForgotPasswordMessage =
        "Nếu tài khoản tồn tại trong hệ thống, mã xác thực OTP đã được gửi đến email đăng ký.";

    private const string NeutralPasswordResetOtpErrorMessage =
        "Mã xác thực OTP không hợp lệ hoặc đã hết hạn.";

    /// <summary>
    /// Gửi mã xác thực OTP khôi phục mật khẩu qua Email
    /// </summary>
    [HttpPost("forgot-password")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Vui lòng nhập địa chỉ email hợp lệ.", StatusCodes.Status400BadRequest));
        }

        try
        {
            await _authService.ForgotPasswordAsync(request, cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { success = true }, NeutralForgotPasswordMessage, StatusCodes.Status200OK));
        }
        catch (KeyNotFoundException)
        {
            // Trả phản hồi trung tính đồng nhất 100% để chống lộ thông tin tài khoản (OWASP Account Enumeration)
            return Ok(ApiResponse<object>.Ok(new { success = true }, NeutralForgotPasswordMessage, StatusCodes.Status200OK));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", ex.Message, StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// Xác thực mã OTP khôi phục mật khẩu
    /// </summary>
    [HttpPost("verify-otp")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyOtp([FromBody] VerifyOtpRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.OtpCode))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Email và mã OTP không được để trống.", StatusCodes.Status400BadRequest));
        }

        try
        {
            await _authService.VerifyOtpAsync(request, cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { success = true }, "Mã xác thực hợp lệ.", StatusCodes.Status200OK));
        }
        catch (KeyNotFoundException)
        {
            return BadRequest(ApiResponse<object>.Fail(
                "OTP_INVALID",
                NeutralPasswordResetOtpErrorMessage,
                StatusCodes.Status400BadRequest));
        }
        catch (ArgumentException)
        {
            return BadRequest(ApiResponse<object>.Fail(
                "OTP_INVALID",
                NeutralPasswordResetOtpErrorMessage,
                StatusCodes.Status400BadRequest));
        }
    }

    /// <summary>
    /// Đặt lại mật khẩu mới với mã OTP hợp lệ
    /// </summary>
    [HttpPost("reset-password")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.OtpCode) || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return BadRequest(ApiResponse<object>.Fail("BAD_REQUEST", "Vui lòng điền đầy đủ email, mã OTP và mật khẩu mới.", StatusCodes.Status400BadRequest));
        }

        try
        {
            await _authService.ResetPasswordAsync(request, cancellationToken);
            return Ok(ApiResponse<object>.Ok(new { success = true }, "Đặt lại mật khẩu thành công. Vui lòng đăng nhập bằng mật khẩu mới.", StatusCodes.Status200OK));
        }
        catch (KeyNotFoundException)
        {
            return BadRequest(ApiResponse<object>.Fail(
                "OTP_INVALID",
                NeutralPasswordResetOtpErrorMessage,
                StatusCodes.Status400BadRequest));
        }
        catch (ArgumentException ex)
        {
            var (code, msg) = ParseCodedMessage(ex.Message, "BAD_REQUEST");
            if (code == "WEAK_PASSWORD")
            {
                return BadRequest(ApiResponse<object>.Fail(code, msg, StatusCodes.Status400BadRequest));
            }

            return BadRequest(ApiResponse<object>.Fail(
                "OTP_INVALID",
                NeutralPasswordResetOtpErrorMessage,
                StatusCodes.Status400BadRequest));
        }
    }

    private ObjectResult ProblemResult(int statusCode, string code, string title, string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = HttpContext?.Request?.Path.Value
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = HttpContext?.TraceIdentifier ?? ActivityTraceFallback();
        return new ObjectResult(problem) { StatusCode = statusCode };
    }

    private static string ActivityTraceFallback()
        => System.Diagnostics.Activity.Current?.Id ?? Guid.NewGuid().ToString("N");

    private static (string Code, string Message) ParseCodedMessage(string rawMessage, string fallbackCode)
    {
        var colonIdx = rawMessage.IndexOf(':');
        if (colonIdx > 1 && colonIdx < 40)
        {
            var candidate = rawMessage[..colonIdx].Trim();
            if (candidate.All(c => char.IsUpper(c) || char.IsDigit(c) || c == '_'))
            {
                return (candidate, rawMessage[(colonIdx + 1)..].Trim());
            }
        }
        return (fallbackCode, rawMessage);
    }

    private static bool IsIpRateLimited(string ip)
    {
        var now = DateTime.UtcNow;
        var queue = OtpIpRateLimits.GetOrAdd(ip, _ => new Queue<DateTime>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > OtpIpWindow)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxOtpSendPerIp)
            {
                return true;
            }

            queue.Enqueue(now);
            return false;
        }
    }
}
