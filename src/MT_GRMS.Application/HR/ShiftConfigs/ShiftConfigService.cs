using System.Globalization;
using System.Text;
using System.Text.Json;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Employees.Validators;
using MT_GRMS.Application.HR.ShiftConfigs.Dtos;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.ShiftConfigs;

public class ShiftConfigService : IShiftConfigService
{
    private static DateTime VnNow => DateTime.UtcNow.AddHours(7);
    private readonly IShiftConfigRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITenantContext _tenantContext;

    public ShiftConfigService(
        IShiftConfigRepository repository,
        IUnitOfWork unitOfWork,
        ITenantContext tenantContext)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _tenantContext = tenantContext;
    }

    // ─── 1. Truy vấn danh sách & chi tiết cấu hình ca ───

    public async Task<PagedResult<ShiftConfigResponse>> GetShiftConfigsPagedAsync(
        ShiftConfigQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _repository.GetPagedListAsync(filter, cancellationToken);

        return new PagedResult<ShiftConfigResponse>
        {
            Items = items.Select(MapToResponse).ToList(),
            Page = filter.Page > 0 ? filter.Page : 1,
            PageSize = filter.PageSize > 0 ? filter.PageSize : 20,
            TotalItems = totalCount
        };
    }

    public async Task<IReadOnlyList<ShiftConfigResponse>> GetShiftConfigsByBranchAsync(
        Guid? branchId,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var shifts = await _repository.GetByBranchIdAsync(branchId, isActive, cancellationToken);
        return shifts.Select(MapToResponse).ToList();
    }

    public async Task<ShiftConfigResponse> GetShiftConfigByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var shift = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("ShiftConfig", id);

        return MapToResponse(shift);
    }

    // ─── 2. Tạo mới, cập nhật, bật/tắt & xóa mềm ca làm việc ───

    public async Task<ShiftConfigResponse> CreateShiftConfigAsync(
        CreateShiftConfigRequest request,
        CancellationToken cancellationToken = default)
    {
        // 1. Phân giải danh sách chi nhánh áp dụng
        var branchIds = request.BranchIds?.Where(g => g != Guid.Empty).Distinct().ToList() ?? new List<Guid>();
        if (branchIds.Count == 0 && request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            branchIds.Add(request.BranchId.Value);
        }
        var primaryBranchId = branchIds.FirstOrDefault();

        // 2. Chuẩn hóa hoặc tự sinh mã ca (CA-...)
        string normalizedCode;
        if (!string.IsNullOrWhiteSpace(request.ShiftCode))
        {
            normalizedCode = request.ShiftCode.Trim().ToUpper();
            if (await _repository.GetByCodeAsync(primaryBranchId, normalizedCode, cancellationToken) != null)
            {
                throw new BusinessException("DUPLICATE_SHIFT_CODE", $"Mã ca '{normalizedCode}' đã tồn tại trong chi nhánh này.");
            }
        }
        else
        {
            var baseCode = GenerateShiftCode(request.ShiftName);
            normalizedCode = baseCode;
            var counter = 1;
            while (await _repository.ExistsAsync(s => s.BranchId == primaryBranchId && s.ShiftCode == normalizedCode && !s.IsDeleted, cancellationToken))
            {
                counter++;
                normalizedCode = $"{baseCode}-{counter}";
            }
        }

        // 3. Kiểm tra trùng tên ca không dấu, trùng 100% khung giờ và thời lượng hợp lệ
        await EnsureNoDuplicateShiftNameAsync(primaryBranchId, request.ShiftName, excludeShiftId: null, cancellationToken);
        await EnsureNoDuplicateTimeRangeAsync(branchIds, request.StartTime, request.EndTime, excludeShiftId: null, cancellationToken);

        var durationHours = ResolveAndValidateDuration(request.StartTime, request.EndTime, request.DurationHours);
        var isCheckInNextDay = request.IsCheckInNextDay ?? (request.EndTime < request.StartTime);

        var shiftConfig = new ShiftConfig
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = primaryBranchId,
            BranchIds = branchIds.Count > 0 ? JsonSerializer.Serialize(branchIds.Select(g => g.ToString())) : null,
            ShiftCode = normalizedCode,
            ShiftName = request.ShiftName.Trim(),
            StartTime = request.StartTime,
            EndTime = request.EndTime,
            DurationHours = durationHours,
            IsCheckInNextDay = isCheckInNextDay,
            Description = request.Description?.Trim(),
            IsActive = request.IsActive,
            CreatedAt = VnNow
        };

        await _repository.AddAsync(shiftConfig, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(shiftConfig);
    }

    public async Task<ShiftConfigResponse> UpdateShiftConfigAsync(
        Guid id,
        UpdateShiftConfigRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("ShiftConfig", id);

        var durationHours = ResolveAndValidateDuration(request.StartTime, request.EndTime, request.DurationHours);
        var isCheckInNextDay = request.IsCheckInNextDay ?? (request.EndTime < request.StartTime);

        // Cập nhật phạm vi chi nhánh nếu request có truyền
        if (request.BranchIds != null && request.BranchIds.Count > 0)
        {
            var branchIds = request.BranchIds.Where(g => g != Guid.Empty).Distinct().ToList();
            shift.BranchIds = JsonSerializer.Serialize(branchIds.Select(g => g.ToString()));
            if (branchIds.Count > 0)
            {
                shift.BranchId = branchIds[0];
            }
        }
        else if (request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            shift.BranchId = request.BranchId.Value;
            shift.BranchIds = JsonSerializer.Serialize(new[] { request.BranchId.Value.ToString() });
        }

        // Kiểm tra trùng mã ca nếu có thay đổi
        if (!string.IsNullOrWhiteSpace(request.ShiftCode))
        {
            var normalizedCode = request.ShiftCode.Trim().ToUpperInvariant();
            if (!string.Equals(shift.ShiftCode, normalizedCode, StringComparison.OrdinalIgnoreCase))
            {
                var existing = await _repository.GetByCodeAsync(shift.BranchId, normalizedCode, cancellationToken);
                if (existing != null && existing.Id != id)
                {
                    throw new BusinessException("DUPLICATE_SHIFT_CODE", $"Mã ca '{normalizedCode}' đã tồn tại trong chi nhánh này.");
                }
            }
            shift.ShiftCode = normalizedCode;
        }

        // Kiểm tra trùng tên ca không dấu & trùng 100% khung giờ (loại trừ chính ca đang sửa)
        await EnsureNoDuplicateShiftNameAsync(shift.BranchId, request.ShiftName, excludeShiftId: id, cancellationToken);
        var effectiveBranchIds = ParseBranchIds(shift.BranchIds, shift.BranchId);
        await EnsureNoDuplicateTimeRangeAsync(effectiveBranchIds, request.StartTime, request.EndTime, excludeShiftId: id, cancellationToken);

        shift.ShiftName = request.ShiftName.Trim();
        shift.StartTime = request.StartTime;
        shift.EndTime = request.EndTime;
        shift.DurationHours = durationHours;
        shift.IsCheckInNextDay = isCheckInNextDay;
        shift.Description = request.Description?.Trim();
        shift.IsActive = request.IsActive;
        shift.UpdatedAt = VnNow;

        _repository.Update(shift);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(shift);
    }

    public async Task<ShiftConfigResponse> UpdateShiftConfigStatusAsync(
        Guid id,
        UpdateShiftConfigStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var shift = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("ShiftConfig", id);

        shift.IsActive = request.IsActive;
        shift.UpdatedAt = VnNow;

        _repository.Update(shift);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(shift);
    }

    public async Task DeleteShiftConfigAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var shift = await _repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("ShiftConfig", id);

        _repository.Delete(shift);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    // ─── 3. Private Helpers: Kiểm tra trùng lặp, tính thời lượng, sinh mã & ánh xạ DTO ───

    /// <summary>Chặn trùng tên ca làm việc trong cùng chi nhánh (so sánh không phân biệt dấu tiếng Việt và hoa/thường).</summary>
    private async Task EnsureNoDuplicateShiftNameAsync(
        Guid branchId,
        string shiftName,
        Guid? excludeShiftId,
        CancellationToken cancellationToken)
    {
        var normalizedName = VietnameseTextNormalizer.NormalizeForComparison(shiftName);
        if (string.IsNullOrEmpty(normalizedName)) return;

        var existingBranchShifts = await _repository.GetByBranchIdAsync(branchId, null, cancellationToken);
        var duplicate = existingBranchShifts.FirstOrDefault(s =>
            (!excludeShiftId.HasValue || s.Id != excludeShiftId.Value) &&
            !s.IsDeleted &&
            VietnameseTextNormalizer.NormalizeForComparison(s.ShiftName) == normalizedName);

        if (duplicate != null)
        {
            throw new BusinessException(
                "DUPLICATE_SHIFT_NAME",
                $"Tên ca làm việc '{shiftName.Trim()}' bị trùng với ca '{duplicate.ShiftName}' đã tồn tại trong chi nhánh (so sánh không phân biệt dấu và hoa/thường).");
        }
    }

    /// <summary>Chặn StartTime == EndTime và chặn trùng lặp 100% khung giờ với ca đang hoạt động cùng chi nhánh.</summary>
    private async Task EnsureNoDuplicateTimeRangeAsync(
        IReadOnlyCollection<Guid> targetBranchIds,
        TimeSpan startTime,
        TimeSpan endTime,
        Guid? excludeShiftId,
        CancellationToken cancellationToken)
    {
        if (startTime == endTime)
        {
            throw new BusinessException(
                "INVALID_SHIFT_DURATION",
                "Giờ bắt đầu và giờ kết thúc ca không được trùng nhau (ca làm việc phải lớn hơn 0 phút).");
        }

        var branchesToCheck = targetBranchIds.Where(g => g != Guid.Empty).Distinct().ToList();
        var branchScopes = branchesToCheck.Count == 0
            ? new Guid?[] { null }
            : branchesToCheck.Select(b => (Guid?)b);

        foreach (var branchScope in branchScopes)
        {
            var activeShifts = await _repository.GetByBranchIdAsync(branchScope, isActive: true, cancellationToken)
                ?? Array.Empty<ShiftConfig>();

            var duplicate = activeShifts.FirstOrDefault(s =>
                !s.IsDeleted &&
                s.IsActive &&
                (!excludeShiftId.HasValue || s.Id != excludeShiftId.Value) &&
                s.StartTime == startTime &&
                s.EndTime == endTime);

            if (duplicate != null)
            {
                var scopeSuffix = branchScope.HasValue ? " trong chi nhánh." : ".";
                throw new BusinessException(
                    "DUPLICATE_SHIFT_TIME",
                    $"Khung giờ {startTime:hh\\:mm} - {endTime:hh\\:mm} bị trùng hoàn toàn với ca '{duplicate.ShiftName}' ({duplicate.ShiftCode}) đang hoạt động{scopeSuffix}");
            }
        }
    }

    /// <summary>Tính thời lượng ca (hỗ trợ ca vắt đêm qua 24h) và kiểm tra điều kiện 0 &lt; durationHours &lt;= 24.</summary>
    private static decimal ResolveAndValidateDuration(TimeSpan startTime, TimeSpan endTime, decimal? requestedDuration)
    {
        var durationHours = requestedDuration ?? CalculateDuration(startTime, endTime);
        if (durationHours <= 0 || durationHours > 24)
        {
            throw new BusinessException(
                "INVALID_SHIFT_DURATION",
                "Thời lượng ca làm việc phải lớn hơn 0 và không được vượt quá 24 giờ.");
        }
        return durationHours;
    }

    private static decimal CalculateDuration(TimeSpan startTime, TimeSpan endTime)
    {
        var diff = endTime >= startTime
            ? endTime - startTime
            : endTime + TimeSpan.FromHours(24) - startTime; // Ca vắt đêm qua ngày hôm sau

        return Math.Round((decimal)diff.TotalHours, 2);
    }

    /// <summary>Tự sinh mã ca theo định dạng `CA-{TEN_KHONG_DAU}`.</summary>
    private static string GenerateShiftCode(string shiftName)
    {
        if (string.IsNullOrWhiteSpace(shiftName))
            return "CA-" + Guid.NewGuid().ToString("N")[..6].ToUpper();

        var sb = new StringBuilder();
        foreach (var c in shiftName.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToUpperInvariant(c));
            }
            else if ((c == ' ' || c == '-' || c == '_') && sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }

        var code = sb.ToString().Trim('-');
        if (string.IsNullOrWhiteSpace(code))
            return "CA-" + Guid.NewGuid().ToString("N")[..6].ToUpper();

        return code.StartsWith("CA-") ? code : $"CA-{code}";
    }

    /// <summary>Parse cột JSON `BranchIds` (có fallback tách dấu phẩy cho dữ liệu cũ) về danh sách Guid hợp lệ.</summary>
    private static List<Guid> ParseBranchIds(string? branchIdsJson, Guid primaryBranchId)
    {
        var result = new List<Guid>();
        if (!string.IsNullOrWhiteSpace(branchIdsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(branchIdsJson);
                if (parsed != null)
                {
                    result.AddRange(parsed.Select(str => Guid.TryParse(str, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty));
                }
            }
            catch
            {
                result.AddRange(branchIdsJson.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(str => Guid.TryParse(str.Trim(), out var g) ? g : Guid.Empty)
                    .Where(g => g != Guid.Empty));
            }
        }

        if (result.Count == 0 && primaryBranchId != Guid.Empty)
        {
            result.Add(primaryBranchId);
        }

        return result.Distinct().ToList();
    }

    private static ShiftConfigResponse MapToResponse(ShiftConfig s) =>
        new(
            s.Id,
            s.BranchId,
            ParseBranchIds(s.BranchIds, s.BranchId),
            s.ShiftCode,
            s.ShiftName,
            s.StartTime,
            s.EndTime,
            s.DurationHours,
            s.IsCheckInNextDay,
            s.Description,
            s.IsActive,
            s.CreatedAt,
            s.UpdatedAt,
            s.Branch?.Name,
            null
        );
}
