using System.Text.Json;
using System.Text.RegularExpressions;
using MT_GRMS.Application.Auth;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.Common.Interfaces;
using MT_GRMS.Application.HR.Employees.Dtos;
using MT_GRMS.Application.HR.Employees.Validators;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Constants;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Entities.Identity;
using MT_GRMS.Domain.Enums;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.Employees;

public class EmployeeService : IEmployeeService
{
    private const string DefaultTenantId = "tenant_mt_mart_01";
    private static DateTime VnNow => DateTime.UtcNow.AddHours(7);

    private readonly IEmployeeRepository _employeeRepository;
    private readonly IUserRepository _userRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;
    private readonly ICloudinaryService? _cloudinaryService;
    private readonly IPasswordHasher _passwordHasher;

    public EmployeeService(
        IEmployeeRepository employeeRepository,
        IUserRepository userRepository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext,
        ICloudinaryService? cloudinaryService = null,
        IPasswordHasher? passwordHasher = null)
    {
        _employeeRepository = employeeRepository;
        _userRepository = userRepository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
        _cloudinaryService = cloudinaryService;
        _passwordHasher = passwordHasher ?? new PasswordHasher();
    }

    // ─── 1. Truy vấn danh sách & chi tiết nhân viên ───

    public async Task<PagedResult<EmployeeSummaryDto>> GetEmployeesPagedAsync(
        EmployeeQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _employeeRepository.GetPagedListAsync(filter, cancellationToken);

        var dtos = items.Select(e => new EmployeeSummaryDto(
            e.Id,
            e.EmployeeCode,
            e.FullName,
            e.Phone,
            e.Email,
            e.AvatarUrl,
            e.Address,
            e.StartDate,
            e.Note,
            e.BranchId,
            e.Branch?.Name ?? "Chưa gán",
            e.Status.ToString().ToLower(),
            e.SalaryType.ToString().ToLower(),
            e.BaseRate,
            e.OtWeekday,
            e.OtSunday,
            e.DebtAmount,
            e.UserId,
            e.User?.UserName,
            e.CreatedAt,
            !string.IsNullOrWhiteSpace(e.FaceDescriptor)
        )).ToList();

        return new PagedResult<EmployeeSummaryDto>
        {
            Items = dtos,
            Page = filter.Page,
            PageSize = filter.PageSize,
            TotalItems = totalCount
        };
    }

    public async Task<EmployeeResponse> GetEmployeeByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {id}");

        return MapToResponse(employee);
    }

    public async Task<EmployeeResponse?> GetEmployeeByUserIdAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByUserIdAsync(userId, cancellationToken);
        if (employee == null && Guid.TryParse(userId, out var empGuid))
        {
            employee = await _employeeRepository.GetByIdAsync(empGuid, cancellationToken);
        }

        return employee == null ? null : MapToResponse(employee);
    }

    // ─── 2. Tạo mới & cập nhật hồ sơ nhân viên ───

    public async Task<EmployeeResponse> CreateEmployeeAsync(
        CreateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
            throw new ArgumentException("Họ và tên nhân viên không được để trống.");
        if (string.IsNullOrWhiteSpace(request.CitizenId))
            throw new ArgumentException("Số CCCD không được để trống.");
        if (string.IsNullOrWhiteSpace(request.Phone))
            throw new ArgumentException("Số điện thoại không được để trống.");
        if (request.BranchId == Guid.Empty)
            throw new ArgumentException("Chi nhánh làm việc bắt buộc phải được chọn.");
        if (request.BaseRate < 0)
            throw new ArgumentException("Mức lương cơ bản không được nhỏ hơn 0.");

        var normalizedCitizenId = NormalizeCitizenId(request.CitizenId);
        var normalizedPhone = NormalizePhoneNumber(request.Phone);
        var phoneVariants = BuildPhoneVariants(normalizedPhone);
        var currentTenantId = _tenantContext.CurrentTenantId ?? DefaultTenantId;

        // 1. Kiểm tra trùng CCCD & SĐT (hỗ trợ cả 0xxx và +84xxx) trong cùng Tenant
        if (await _employeeRepository.ExistsAsync(e => e.CitizenId == normalizedCitizenId, cancellationToken))
            throw new BusinessException("DUPLICATE_CITIZEN_ID", $"Số CCCD '{normalizedCitizenId}' đã tồn tại trong hệ thống.");

        if (await _employeeRepository.ExistsAsync(e => phoneVariants.Contains(e.Phone), cancellationToken))
            throw new BusinessException("DUPLICATE_PHONE", $"Số điện thoại '{normalizedPhone}' đã được đăng ký cho nhân viên khác.");

        // 2. Xác định mã nhân viên: chuẩn hóa mã nhập tay hoặc tự sinh mã tuần tự NV0001
        var employeeCode = await ResolveOrGenerateEmployeeCodeAsync(request.EmployeeCode, cancellationToken);

        // 3. Giải phóng unique field trên bản ghi đã soft-delete (nếu có) & kiểm tra hệ số OT
        await ReleaseDeletedEmployeeUniqueFieldsAsync(currentTenantId, normalizedCitizenId, normalizedPhone, employeeCode, null, cancellationToken);
        ValidateOtRates(request.OtWeekday, request.OtSunday);

        // 4. Upload/chuẩn hóa ảnh đại diện và ảnh mẫu FaceID
        var (resolvedAvatarUrl, resolvedFaceImageUrls) = await ResolveEmployeeMediaAsync(
            request.AvatarUrl, request.FaceImageUrls, employeeCode, cancellationToken);

        var salaryType = ParseSalaryType(request.SalaryType);
        var isMonthlyContract = salaryType == SalaryType.Monthly && request.HasLaborContract;

        var employee = new Employee
        {
            TenantId = currentTenantId,
            BranchId = request.BranchId,
            EmployeeCode = employeeCode,
            FullName = request.FullName.Trim(),
            CitizenId = normalizedCitizenId,
            DateOfBirth = request.DateOfBirth,
            Gender = request.Gender,
            Phone = normalizedPhone,
            Email = TrimOrNull(request.Email),
            AvatarUrl = resolvedAvatarUrl,
            FaceDescriptor = TrimOrNull(request.FaceDescriptor),
            FaceImageUrls = resolvedFaceImageUrls,
            FaceRegisteredAt = !string.IsNullOrWhiteSpace(request.FaceDescriptor) ? VnNow : null,
            Address = TrimOrNull(request.Address),
            StartDate = request.StartDate ?? VnNow.Date,
            Note = TrimOrNull(request.Note),
            OtWeekday = TrimOrNull(request.OtWeekday),
            OtSunday = TrimOrNull(request.OtSunday),
            SalaryType = salaryType,
            BaseRate = request.BaseRate,
            HasLaborContract = isMonthlyContract,
            InsuranceBaseSalary = isMonthlyContract ? (request.InsuranceBaseSalary ?? request.BaseRate) : null,
            BankAccountNumber = TrimOrNull(request.BankAccountNumber),
            BankName = TrimOrNull(request.BankName),
            BankAccountHolder = TrimOrNull(request.BankAccountHolder)?.ToUpperInvariant(),
            Status = EmployeeStatus.Active
        };

        employee.Allowances = MapAllowances(request.Allowances, employee.Id, currentTenantId);

        // 5. Tạo mới hoặc liên kết tài khoản Identity (nếu có cung cấp UserName / UserId)
        if (!string.IsNullOrWhiteSpace(request.UserName))
        {
            if (!string.IsNullOrEmpty(request.Password) && !EmployeePasswordPolicy.IsValid(request.Password))
                throw new ArgumentException(EmployeePasswordPolicy.ErrorMessage);

            await CreateAndLinkIdentityUserAsync(
                employee, currentTenantId, request.UserName, request.Password, request.Role, employee.FullName, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(request.UserId))
        {
            employee.UserId = request.UserId.Trim();
        }

        await _employeeRepository.AddAsync(employee, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // Nạp lại chi tiết để có đầy đủ thông tin Branch
        var created = await _employeeRepository.GetByIdAsync(employee.Id, cancellationToken);
        return MapToResponse(created ?? employee);
    }

    public async Task<EmployeeResponse> UpdateEmployeeAsync(
        Guid id,
        UpdateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {id}");

        var normalizedCitizenId = NormalizeCitizenId(request.CitizenId);
        var normalizedPhone = NormalizePhoneNumber(request.Phone);

        // 1. Chỉ kiểm tra trùng CCCD / SĐT khi giá trị thực sự thay đổi so với hồ sơ hiện tại
        if (!string.Equals(NormalizeCitizenId(employee.CitizenId), normalizedCitizenId, StringComparison.OrdinalIgnoreCase)
            && await _employeeRepository.ExistsAsync(e => e.Id != id && e.CitizenId == normalizedCitizenId, cancellationToken))
        {
            throw new BusinessException("DUPLICATE_CITIZEN_ID", $"Số CCCD '{normalizedCitizenId}' đã tồn tại trong hệ thống.");
        }

        if (!string.Equals(NormalizePhoneNumber(employee.Phone), normalizedPhone, StringComparison.OrdinalIgnoreCase))
        {
            var phoneVariants = BuildPhoneVariants(normalizedPhone);
            if (await _employeeRepository.ExistsAsync(e => e.Id != id && phoneVariants.Contains(e.Phone), cancellationToken))
            {
                throw new BusinessException("DUPLICATE_PHONE", $"Số điện thoại '{normalizedPhone}' đã được đăng ký cho nhân viên khác.");
            }
        }

        await ReleaseDeletedEmployeeUniqueFieldsAsync(employee.TenantId, normalizedCitizenId, normalizedPhone, null, id, cancellationToken);
        ValidateOtRates(request.OtWeekday, request.OtSunday);

        // 2. Cập nhật thông tin hồ sơ, lương & phụ cấp
        var salaryType = ParseSalaryType(request.SalaryType);
        var isMonthlyContract = salaryType == SalaryType.Monthly && request.HasLaborContract;

        employee.FullName = request.FullName.Trim();
        employee.CitizenId = normalizedCitizenId;
        employee.Phone = normalizedPhone;
        employee.BranchId = request.BranchId;
        employee.Email = TrimOrNull(request.Email);
        employee.Address = TrimOrNull(request.Address);
        employee.StartDate = request.StartDate;
        employee.Note = TrimOrNull(request.Note);
        employee.OtWeekday = TrimOrNull(request.OtWeekday);
        employee.OtSunday = TrimOrNull(request.OtSunday);
        employee.DateOfBirth = request.DateOfBirth;
        employee.Gender = request.Gender;
        employee.SalaryType = salaryType;
        employee.BaseRate = request.BaseRate;
        employee.HasLaborContract = isMonthlyContract;
        employee.InsuranceBaseSalary = isMonthlyContract ? (request.InsuranceBaseSalary ?? request.BaseRate) : null;
        employee.BankAccountNumber = TrimOrNull(request.BankAccountNumber);
        employee.BankName = TrimOrNull(request.BankName);
        employee.BankAccountHolder = TrimOrNull(request.BankAccountHolder)?.ToUpperInvariant();

        if (request.Allowances != null)
        {
            _employeeRepository.SyncAllowances(employee, request.Allowances, employee.TenantId);
        }

        if (request.AvatarUrl != null || request.FaceImageUrls != null)
        {
            var (resolvedAvatarUrl, resolvedFaceImageUrls) = await ResolveEmployeeMediaAsync(
                request.AvatarUrl, request.FaceImageUrls, employee.EmployeeCode, cancellationToken);

            if (request.AvatarUrl != null) employee.AvatarUrl = resolvedAvatarUrl;
            if (request.FaceImageUrls != null) employee.FaceImageUrls = resolvedFaceImageUrls;
        }

        if (request.FaceDescriptor != null)
        {
            employee.FaceDescriptor = TrimOrNull(request.FaceDescriptor);
            employee.FaceRegisteredAt = !string.IsNullOrWhiteSpace(request.FaceDescriptor) ? VnNow : null;
        }

        employee.UpdatedAt = VnNow;

        // 3. Tạo mới hoặc cập nhật tài khoản Identity liên kết (nếu có cung cấp UserName / UserId)
        if (!string.IsNullOrWhiteSpace(request.UserName))
        {
            if (!string.IsNullOrEmpty(request.Password) && !EmployeePasswordPolicy.IsValid(request.Password))
                throw new ArgumentException(EmployeePasswordPolicy.ErrorMessage);

            if (string.IsNullOrEmpty(employee.UserId))
            {
                if (employee.Status == EmployeeStatus.Inactive)
                    throw new BusinessException("EMPLOYEE_INACTIVE", "Không thể cấp tài khoản đăng nhập cho nhân viên đã ngừng làm việc.");

                await CreateAndLinkIdentityUserAsync(
                    employee, employee.TenantId, request.UserName, request.Password, request.Role, employee.FullName, cancellationToken);
            }
            else
            {
                var existingLinkedUser = await _userRepository.GetByIdAsync(employee.UserId, cancellationToken);
                if (existingLinkedUser != null)
                {
                    await ApplyIdentityUserUpdateAsync(
                        existingLinkedUser, request.UserName, request.Password, employee.FullName, ignoreWhitespacePassword: true, cancellationToken);
                    employee.User = existingLinkedUser;
                }
                else
                {
                    await CreateAndLinkIdentityUserAsync(
                        employee, employee.TenantId, request.UserName, request.Password, request.Role, employee.FullName, cancellationToken);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.UserId))
        {
            employee.UserId = request.UserId.Trim();
        }

        _employeeRepository.Update(employee);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var updated = await _employeeRepository.GetByIdAsync(id, cancellationToken);
        return MapToResponse(updated ?? employee);
    }

    // ─── 3. Đổi trạng thái, xóa bảo toàn lịch sử & đăng ký FaceID ───

    public async Task<bool> UpdateStatusAsync(
        Guid id,
        string status,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {id}");

        var normalizedStatus = status.Trim().ToLower();
        if (normalizedStatus is not ("active" or "inactive"))
            throw new ArgumentException("Trạng thái nhân viên chỉ chấp nhận 'active' hoặc 'inactive'.");

        var isActivating = normalizedStatus == "active";
        employee.Status = isActivating ? EmployeeStatus.Active : EmployeeStatus.Inactive;
        employee.UpdatedAt = VnNow;

        await SyncLinkedUserLockAsync(employee, isActivating, cancellationToken);

        _employeeRepository.Update(employee);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteEmployeeAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {id}");

        // Business Rule: Nhân viên đã có lịch làm việc / phiếu lương không được xóa khỏi danh sách,
        // chỉ chuyển sang trạng thái Inactive và khóa tài khoản liên kết để bảo toàn lịch sử.
        if (await _employeeRepository.HasWorkOrPayrollHistoryAsync(id, cancellationToken))
        {
            await SyncLinkedUserLockAsync(employee, false, cancellationToken);

            employee.IsDeleted = false;
            employee.Status = EmployeeStatus.Inactive;
            employee.UpdatedAt = VnNow;

            _employeeRepository.Update(employee);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            throw new BusinessException(
                "EMPLOYEE_HAS_WORK_HISTORY",
                $"Nhân viên \"{employee.FullName}\" ({employee.EmployeeCode}) đã có lịch làm việc hoặc phiếu lương nên hệ thống không được phép xóa cứng. Trạng thái nhân viên đã được chuyển sang \"Ngừng làm việc\" (Đã nghỉ) và tài khoản đăng nhập liên kết đã bị khóa.");
        }

        // Nhân viên chưa có lịch sử công/lương: xóa phụ cấp, khóa tài khoản liên kết và soft-delete
        if (employee.Allowances != null && employee.Allowances.Count > 0)
        {
            _employeeRepository.RemoveAllowances(employee.Allowances.ToList());
        }

        await SyncLinkedUserLockAsync(employee, false, cancellationToken);

        employee.IsDeleted = true;
        employee.Status = EmployeeStatus.Inactive;
        employee.UpdatedAt = VnNow;

        _employeeRepository.Update(employee);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> RegisterFaceDescriptorAsync(
        Guid employeeId,
        string faceDescriptor,
        string? faceImageUrls = null,
        CancellationToken cancellationToken = default)
    {
        var employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID '{employeeId}'.");

        employee.FaceDescriptor = TrimOrNull(faceDescriptor);
        if (faceImageUrls != null)
        {
            employee.FaceImageUrls = TrimOrNull(faceImageUrls);
        }
        employee.FaceRegisteredAt = !string.IsNullOrWhiteSpace(faceDescriptor) ? VnNow : null;
        employee.UpdatedAt = VnNow;

        _employeeRepository.Update(employee);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    // ─── 4. Cấp & cập nhật tài khoản đăng nhập (Identity) ───

    public async Task<string> CreateIdentityAccountAsync(
        Guid employeeId,
        CreateIdentityAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Username))
            throw new ArgumentException("Tên đăng nhập không được để trống.");
        if (string.IsNullOrWhiteSpace(request.Password))
            throw new ArgumentException("Mật khẩu không được để trống.");
        if (!EmployeePasswordPolicy.IsValid(request.Password))
            throw new ArgumentException(EmployeePasswordPolicy.ErrorMessage);

        var employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {employeeId}");

        if (employee.Status == EmployeeStatus.Inactive)
            throw new BusinessException("EMPLOYEE_INACTIVE", "Không thể cấp tài khoản đăng nhập cho nhân viên đã ngừng làm việc.");
        if (!string.IsNullOrEmpty(employee.UserId))
            throw new BusinessException("CONFLICT", "Nhân viên này đã được cấp tài khoản đăng nhập trước đó.");

        var currentTenantId = _tenantContext.CurrentTenantId ?? DefaultTenantId;
        var displayName = TrimOrNull(request.DisplayName) ?? employee.FullName;

        var newUser = await CreateAndLinkIdentityUserAsync(
            employee, currentTenantId, request.Username, request.Password, request.Role, displayName, cancellationToken);

        employee.UpdatedAt = VnNow;
        _employeeRepository.Update(employee);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return newUser.Id;
    }

    public async Task<string> UpdateIdentityAccountAsync(
        Guid employeeId,
        CreateIdentityAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Username))
            throw new ArgumentException("Tên đăng nhập không được để trống.");
        if (!string.IsNullOrEmpty(request.Password) && !EmployeePasswordPolicy.IsValid(request.Password))
            throw new ArgumentException(EmployeePasswordPolicy.ErrorMessage);

        var employee = await _employeeRepository.GetByIdAsync(employeeId, cancellationToken)
            ?? throw new NotFoundException($"Không tìm thấy nhân viên với ID: {employeeId}");

        if (employee.Status == EmployeeStatus.Inactive)
            throw new BusinessException("EMPLOYEE_INACTIVE", "Không thể cập nhật tài khoản cho nhân viên đã ngừng làm việc (tài khoản đang bị khóa).");
        if (string.IsNullOrEmpty(employee.UserId))
            throw new NotFoundException("Nhân viên này chưa được cấp tài khoản để cập nhật.");

        var user = await _userRepository.GetByIdAsync(employee.UserId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy tài khoản người dùng tương ứng.");

        await ApplyIdentityUserUpdateAsync(
            user, request.Username, request.Password, TrimOrNull(request.DisplayName), ignoreWhitespacePassword: false, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return user.Id;
    }

    // ─── 5. Private Helpers: Quy tắc nghiệp vụ, chuẩn hóa & ánh xạ DTO ───

    /// <summary>Chuẩn hóa mã nhân viên nhập tay hoặc tự sinh mã tuần tự dạng NV0001 tránh trùng cả bản ghi xóa mềm.</summary>
    private async Task<string> ResolveOrGenerateEmployeeCodeAsync(string? requestedCode, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(requestedCode))
        {
            var code = requestedCode.Trim().ToUpperInvariant();
            if (!Regex.IsMatch(code, @"^[A-Z0-9_-]{1,30}$"))
                throw new ArgumentException("Mã nhân viên chỉ gồm chữ cái không dấu, số, gạch ngang/dưới và tối đa 30 ký tự.");

            if (await _employeeRepository.ExistsAsync(e => e.EmployeeCode == code, cancellationToken))
                throw new BusinessException("EMPLOYEE_CODE_EXISTS", $"Mã nhân viên '{code}' đã tồn tại trong hệ thống.");

            return code;
        }

        var maxCode = await _employeeRepository.GetMaxSequentialCodeAsync("NV", 6, cancellationToken);
        var nextNumber = 1;
        if (!string.IsNullOrEmpty(maxCode)
            && maxCode.StartsWith("NV", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(maxCode[2..], out var currentNumber))
        {
            nextNumber = currentNumber + 1;
        }

        var generated = $"NV{nextNumber:D4}";
        while (await _employeeRepository.ExistsIgnoringFiltersAsync(e => e.EmployeeCode == generated, cancellationToken))
        {
            nextNumber++;
            generated = $"NV{nextNumber:D4}";
        }

        return generated;
    }

    /// <summary>Tạo mới tài khoản Identity + gán TenantUser và liên kết vào hồ sơ nhân viên (dùng chung cho Create/Update/CreateIdentityAccount).</summary>
    private async Task<User> CreateAndLinkIdentityUserAsync(
        Employee employee,
        string tenantId,
        string rawUsername,
        string? rawPassword,
        string? rawRole,
        string displayName,
        CancellationToken cancellationToken)
    {
        var normalizedUsername = rawUsername.Trim();
        if (await _userRepository.GetByUsernameAsync(normalizedUsername, cancellationToken) != null)
            throw new BusinessException("DUPLICATE_USERNAME", $"Tên đăng nhập '{normalizedUsername}' đã tồn tại trong hệ thống.");

        var newUser = await BuildSafeEmployeeIdentityUserAsync(
            normalizedUsername, rawPassword, displayName, employee.Email, employee.Phone, cancellationToken);

        newUser.TenantUsers.Add(new TenantUser
        {
            TenantId = tenantId,
            UserId = newUser.Id,
            Role = NormalizeStaffRole(rawRole),
            IsActive = true,
            AssignedAt = VnNow
        });

        await _userRepository.AddAsync(newUser, cancellationToken);
        employee.UserId = newUser.Id;
        employee.User = newUser;
        return newUser;
    }

    /// <summary>Cập nhật username, mật khẩu (thu hồi RefreshToken) và tên hiển thị cho tài khoản Identity đã liên kết.</summary>
    private async Task ApplyIdentityUserUpdateAsync(
        User user,
        string rawUsername,
        string? rawPassword,
        string? displayName,
        bool ignoreWhitespacePassword,
        CancellationToken cancellationToken)
    {
        var normalizedUsername = rawUsername.Trim();
        if (!string.Equals(user.UserName, normalizedUsername, StringComparison.OrdinalIgnoreCase))
        {
            var existingUser = await _userRepository.GetByUsernameAsync(normalizedUsername, cancellationToken);
            if (existingUser != null && existingUser.Id != user.Id)
                throw new BusinessException("DUPLICATE_USERNAME", $"Tên đăng nhập '{normalizedUsername}' đã tồn tại trong hệ thống.");

            user.UserName = normalizedUsername;
        }

        var hasNewPassword = ignoreWhitespacePassword
            ? !string.IsNullOrWhiteSpace(rawPassword)
            : !string.IsNullOrEmpty(rawPassword);

        if (hasNewPassword)
        {
            user.PasswordHash = _passwordHasher.HashPassword(rawPassword!);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.RefreshToken = null;
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            user.FullName = displayName;
        }

        _userRepository.Update(user);
    }

    /// <summary>Khóa hoặc mở khóa đồng bộ User.IsActive, TenantUsers.IsActive và thu hồi RefreshToken khi khóa.</summary>
    private async Task SyncLinkedUserLockAsync(Employee employee, bool isActive, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(employee.UserId)) return;

        var user = await _userRepository.GetByIdAsync(employee.UserId, cancellationToken);
        if (user == null) return;

        user.IsActive = isActive;
        if (!isActive)
        {
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
        }

        if (user.TenantUsers != null)
        {
            foreach (var tenantUser in user.TenantUsers)
            {
                if (string.IsNullOrEmpty(employee.TenantId) || tenantUser.TenantId == employee.TenantId)
                {
                    tenantUser.IsActive = isActive;
                }
            }
        }

        _userRepository.Update(user);
    }

    /// <summary>Gắn hậu tố `_del_{6kýtựId}` lên bản ghi đã soft-delete để giải phóng Unique Index (CCCD, SĐT, Mã NV) cho hồ sơ mới.</summary>
    private async Task ReleaseDeletedEmployeeUniqueFieldsAsync(
        string tenantId,
        string citizenId,
        string phone,
        string? employeeCode,
        Guid? excludeId,
        CancellationToken cancellationToken)
    {
        var deletedMatch = await _employeeRepository.GetDeletedDuplicateAsync(
            tenantId, citizenId, phone, employeeCode, excludeId, cancellationToken);

        while (deletedMatch != null)
        {
            var suffix = $"_del_{deletedMatch.Id.ToString("N")[..6]}";
            if (deletedMatch.CitizenId == citizenId)
                deletedMatch.CitizenId = Truncate(deletedMatch.CitizenId + suffix, 20);
            if (deletedMatch.Phone == phone)
                deletedMatch.Phone = Truncate(deletedMatch.Phone + suffix, 20);
            if (!string.IsNullOrEmpty(employeeCode) && deletedMatch.EmployeeCode == employeeCode)
                deletedMatch.EmployeeCode = Truncate(deletedMatch.EmployeeCode + suffix, 30);

            _employeeRepository.Update(deletedMatch);

            deletedMatch = await _employeeRepository.GetDeletedDuplicateAsync(
                tenantId, citizenId, phone, employeeCode, deletedMatch.Id, cancellationToken);
        }
    }

    /// <summary>Khởi tạo thực thể User mới (Uuid7), tự xử lý tránh đụng Unique Index Email/Phone của User khác.</summary>
    private async Task<User> BuildSafeEmployeeIdentityUserAsync(
        string normalizedUsername,
        string? password,
        string fullName,
        string? employeeEmail,
        string? employeePhone,
        CancellationToken cancellationToken)
    {
        var newUserId = Uuid7.NewString();
        var candidateEmail = TrimOrNull(employeeEmail) ?? $"{normalizedUsername}@mtgrms.vn";
        var normalizedEmail = candidateEmail.ToLowerInvariant();

        // Tránh vi phạm Unique Index IX_Users_Email / IX_Users_Phone nếu trùng với StoreOwner hoặc tài khoản cũ
        var emailConflict = await _userRepository.FindAsync(
            u => u.NormalizedEmail == normalizedEmail || u.Email.ToLower() == normalizedEmail,
            cancellationToken);
        if (emailConflict.Count > 0)
        {
            candidateEmail = $"{normalizedUsername}.{newUserId[..6]}@mtgrms.vn";
            normalizedEmail = candidateEmail.ToLowerInvariant();
        }

        var candidatePhone = string.IsNullOrWhiteSpace(employeePhone) ? null : NormalizePhoneNumber(employeePhone);
        if (!string.IsNullOrEmpty(candidatePhone))
        {
            var phoneVariants = BuildPhoneVariants(candidatePhone);
            var phoneConflict = await _userRepository.FindAsync(
                u => u.Phone != null && phoneVariants.Contains(u.Phone),
                cancellationToken);
            if (phoneConflict.Count > 0)
            {
                candidatePhone = null;
            }
        }

        var rawPassword = !string.IsNullOrWhiteSpace(password) ? password : "Staff@123456";
        return new User
        {
            Id = newUserId,
            UserName = normalizedUsername,
            PasswordHash = _passwordHasher.HashPassword(rawPassword),
            FullName = fullName,
            Email = candidateEmail,
            NormalizedEmail = normalizedEmail,
            Phone = candidatePhone,
            NormalizedPhone = candidatePhone,
            IsActive = true
        };
    }

    /// <summary>Upload các ảnh dạng DataURL (avatar & ảnh mẫu FaceID) lên Cloudinary và trả về URL chuẩn.</summary>
    private async Task<(string? AvatarUrl, string? FaceImageUrlsJson)> ResolveEmployeeMediaAsync(
        string? rawAvatarUrl,
        string? rawFaceImageUrlsJson,
        string employeeCode,
        CancellationToken cancellationToken)
    {
        var uploadedCache = new Dictionary<string, string>(StringComparer.Ordinal);
        const string folder = "mtgrms/employees";

        var resolvedAvatar = string.IsNullOrWhiteSpace(rawAvatarUrl)
            ? null
            : await CloudinaryDataUrlHelper.ResolveImageUrlAsync(
                _cloudinaryService, rawAvatarUrl, folder, employeeCode, cancellationToken, uploadedCache);

        var resolvedFaceUrlsJson = TrimOrNull(rawFaceImageUrlsJson);
        if (resolvedFaceUrlsJson != null)
        {
            if (resolvedFaceUrlsJson.StartsWith('['))
            {
                try
                {
                    var items = JsonSerializer.Deserialize<List<string>>(resolvedFaceUrlsJson);
                    if (items != null)
                    {
                        var resolvedItems = await CloudinaryDataUrlHelper.ResolveImageUrlsAsync(
                            _cloudinaryService, items, folder, employeeCode, cancellationToken, uploadedCache);
                        resolvedFaceUrlsJson = resolvedItems.Count > 0 ? JsonSerializer.Serialize(resolvedItems) : null;
                    }
                }
                catch (JsonException)
                {
                    // Giữ nguyên nếu chuỗi không phải JSON array hợp lệ
                }
            }
            else if (CloudinaryDataUrlHelper.IsDataImageUrl(resolvedFaceUrlsJson))
            {
                resolvedFaceUrlsJson = await CloudinaryDataUrlHelper.ResolveImageUrlAsync(
                    _cloudinaryService, resolvedFaceUrlsJson, folder, employeeCode, cancellationToken, uploadedCache);
            }
        }

        return (resolvedAvatar, resolvedFaceUrlsJson);
    }

    private static EmployeeResponse MapToResponse(Employee e)
    {
        var role = e.User?.TenantUsers?.FirstOrDefault()?.Role;

        return new EmployeeResponse(
            e.Id,
            e.EmployeeCode,
            e.FullName,
            e.CitizenId,
            e.DateOfBirth,
            e.Gender,
            e.Phone,
            e.Email,
            e.Address,
            e.StartDate,
            e.Note,
            e.AvatarUrl,
            e.BranchId,
            e.Branch?.Name ?? "Chưa gán",
            e.UserId,
            e.User?.UserName,
            role,
            e.SalaryType.ToString().ToLower(),
            e.BaseRate,
            e.OtWeekday,
            e.OtSunday,
            e.Allowances.Select(a => new EmployeeAllowanceDto(a.Name, a.Amount, a.Id)).ToList(),
            e.DebtAmount,
            e.Status.ToString().ToLower(),
            e.BankAccountNumber,
            e.BankName,
            e.BankAccountHolder,
            e.CreatedAt,
            e.UpdatedAt,
            e.FaceDescriptor,
            e.FaceImageUrls,
            e.FaceRegisteredAt,
            e.HasLaborContract,
            e.InsuranceBaseSalary
        );
    }

    private static List<EmployeeAllowance> MapAllowances(List<EmployeeAllowanceDto>? allowances, Guid employeeId = default, string tenantId = "")
    {
        if (allowances == null || allowances.Count == 0)
            return new List<EmployeeAllowance>();

        return allowances
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => new EmployeeAllowance
            {
                EmployeeId = employeeId,
                TenantId = tenantId,
                Name = a.Name.Trim(),
                Amount = Math.Max(0, a.Amount)
            })
            .ToList();
    }

    private static void ValidateOtRates(string? otWeekday, string? otSunday)
    {
        ValidateSingleOtRate(otWeekday, "Hệ số làm thêm giờ (OT) ngày thường không được nhỏ hơn 100%.");
        ValidateSingleOtRate(otSunday, "Hệ số làm thêm giờ (OT) Chủ nhật / Nghỉ tuần không được nhỏ hơn 100%.");
    }

    private static void ValidateSingleOtRate(string? rawRate, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawRate)) return;
        var numeric = rawRate.Trim().TrimEnd('%');
        if (!decimal.TryParse(numeric, out var val) || val < 100m)
            throw new BusinessException("INVALID_OT_RATE", errorMessage);
    }

    private static SalaryType ParseSalaryType(string? salaryType)
    {
        if (string.IsNullOrWhiteSpace(salaryType))
            return SalaryType.Monthly;

        if (Enum.TryParse<SalaryType>(salaryType, true, out var result))
            return result;

        return salaryType.Trim().ToLower() switch
        {
            "theothang" or "thang" or "monthly" => SalaryType.Monthly,
            "theogio" or "gio" or "hourly" => SalaryType.Hourly,
            "theoca" or "ca" or "shift" => SalaryType.Shift,
            _ => SalaryType.Monthly
        };
    }

    private static string NormalizeCitizenId(string? citizenId) =>
        string.IsNullOrWhiteSpace(citizenId) ? string.Empty : Regex.Replace(citizenId.Trim(), @"\s+", "");

    private static string NormalizePhoneNumber(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return string.Empty;

        var cleaned = phone.Trim().Replace(" ", "").Replace(".", "").Replace("-", "");
        if (cleaned.StartsWith("+84", StringComparison.OrdinalIgnoreCase))
            return "0" + cleaned[3..];
        if (cleaned.StartsWith("84") && cleaned.Length == 11)
            return "0" + cleaned[2..];

        return cleaned;
    }

    private static List<string> BuildPhoneVariants(string normalizedPhone)
    {
        var variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedPhone };
        if (normalizedPhone.StartsWith("0") && normalizedPhone.Length == 10)
        {
            variants.Add("+84" + normalizedPhone[1..]);
            variants.Add("84" + normalizedPhone[1..]);
        }
        return variants.ToList();
    }

    private static string NormalizeStaffRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return SystemRoles.Staff;
        var upper = role.Trim().ToUpper();
        return upper == "EMPLOYEE" ? SystemRoles.Staff : upper;
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
