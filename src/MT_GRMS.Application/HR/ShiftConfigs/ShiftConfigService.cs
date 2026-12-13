using System.Globalization;
using System.Text;
using System.Text.Json;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.Employees.Validators;
using MT_GRMS.Application.HR.ShiftConfigs.Dtos;
using MT_GRMS.Domain.Common;
using MT_GRMS.Domain.Entities.HR;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.ShiftConfigs;

public class ShiftConfigService : IShiftConfigService
{
    private static DateTime VnNow => VietnamTime.Now;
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

    /// <summary>Lấy danh sách cấu hình ca làm việc có phân trang theo bộ lọc.</summary>
    public async Task<PagedResult<ShiftConfigResponse>> GetShiftConfigsPagedAsync(
        ShiftConfigQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var pagedResult = await _repository.GetPagedListAsync(filter, cancellationToken);
        List<ShiftConfigResponse> responseItems = pagedResult.Item1
            .Select(MapToResponse)
            .ToList();

        int page = filter.Page > 0 ? filter.Page : 1;
        int pageSize = filter.PageSize > 0 ? filter.PageSize : 20;

        return new PagedResult<ShiftConfigResponse>
        {
            Items = responseItems,
            Page = page,
            PageSize = pageSize,
            TotalItems = pagedResult.Item2
        };
    }

    /// <summary>Lấy thông tin chi tiết một cấu hình ca làm việc theo ID.</summary>
    public async Task<ShiftConfigResponse> GetShiftConfigByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        ShiftConfig? shift = await _repository.GetByIdAsync(id, cancellationToken);
        if (shift == null)
        {
            throw new NotFoundException("ShiftConfig", id);
        }

        return MapToResponse(shift);
    }

    // ─── 2. Tạo mới, cập nhật, bật/tắt & xóa mềm ca làm việc ───

    /// <summary>Tạo mới cấu hình ca làm việc và kiểm tra trùng mã, tên, khung giờ.</summary>
    public async Task<ShiftConfigResponse> CreateShiftConfigAsync(
        CreateShiftConfigRequest request,
        CancellationToken cancellationToken = default)
    {
        // 1. Phân giải danh sách chi nhánh áp dụng
        var branchIds = new List<Guid>();
        if (request.BranchIds != null)
        {
            branchIds = request.BranchIds
                .Where(branchId => branchId != Guid.Empty)
                .Distinct()
                .ToList();
        }

        if (branchIds.Count == 0 && request.BranchId.HasValue && request.BranchId.Value != Guid.Empty)
        {
            branchIds.Add(request.BranchId.Value);
        }

        Guid primaryBranchId = branchIds.FirstOrDefault();

        // 2. Chuẩn hóa hoặc tự sinh mã ca (CA-...)
        string normalizedCode;
        if (!string.IsNullOrWhiteSpace(request.ShiftCode))
        {
            normalizedCode = request.ShiftCode.Trim().ToUpper();
            ShiftConfig? existingShift = await _repository.GetByCodeAsync(primaryBranchId, normalizedCode, cancellationToken);
            if (existingShift != null)
            {
                throw new BusinessException("DUPLICATE_SHIFT_CODE", $"Mã ca '{normalizedCode}' đã tồn tại trong chi nhánh này.");
            }
        }
        else
        {
            string baseCode = GenerateShiftCode(request.ShiftName);
            normalizedCode = baseCode;
            int counter = 1;
            while (await _repository.ExistsAsync(s => s.BranchId == primaryBranchId && s.ShiftCode == normalizedCode && !s.IsDeleted, cancellationToken))
            {
                counter++;
                normalizedCode = $"{baseCode}-{counter}";
            }
        }

        // 3. Kiểm tra trùng tên ca không dấu trên tất cả chi nhánh áp dụng, trùng 100% khung giờ và thời lượng hợp lệ
        List<Guid> nameCheckBranchIds = branchIds.Count > 0 ? branchIds : new List<Guid> { primaryBranchId };
        foreach (Guid branchIdToCheck in nameCheckBranchIds)
        {
            await EnsureNoDuplicateShiftNameAsync(branchIdToCheck, request.ShiftName, excludeShiftId: null, cancellationToken);
        }
        await EnsureNoDuplicateTimeRangeAsync(branchIds, request.StartTime, request.EndTime, excludeShiftId: null, cancellationToken);

        decimal durationHours = ResolveAndValidateDuration(request.StartTime, request.EndTime, request.DurationHours);
        bool isCheckInNextDay = request.IsCheckInNextDay.HasValue
            ? request.IsCheckInNextDay.Value
            : request.EndTime < request.StartTime;

        string? serializedBranchIds = null;
        if (branchIds.Count > 0)
        {
            List<string> branchIdStrings = branchIds
                .Select(branchId => branchId.ToString())
                .ToList();
            serializedBranchIds = JsonSerializer.Serialize(branchIdStrings);
        }

        var shiftConfig = new ShiftConfig
        {
            TenantId = _tenantContext.CurrentTenantId,
            BranchId = primaryBranchId,
            BranchIds = serializedBranchIds,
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

    /// <summary>Cập nhật thông tin cấu hình ca làm việc theo ID.</summary>
    public async Task<ShiftConfigResponse> UpdateShiftConfigAsync(
        Guid id,
        UpdateShiftConfigRequest request,
        CancellationToken cancellationToken = default)
    {
        ShiftConfig? shift = await _repository.GetByIdAsync(id, cancellationToken);
        if (shift == null)
        {
            throw new NotFoundException("ShiftConfig", id);
        }

        decimal durationHours = ResolveAndValidateDuration(request.StartTime, request.EndTime, request.DurationHours);
        bool isCheckInNextDay = request.IsCheckInNextDay.HasValue
            ? request.IsCheckInNextDay.Value
            : request.EndTime < request.StartTime;

        // Cập nhật phạm vi chi nhánh nếu request có truyền
        if (request.BranchIds != null && request.BranchIds.Count > 0)
        {
            List<Guid> branchIds = request.BranchIds
                .Where(branchId => branchId != Guid.Empty)
                .Distinct()
                .ToList();
            List<string> branchIdStrings = branchIds
                .Select(branchId => branchId.ToString())
                .ToList();

            shift.BranchIds = JsonSerializer.Serialize(branchIdStrings);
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
            string normalizedCode = request.ShiftCode.Trim().ToUpperInvariant();
            if (!string.Equals(shift.ShiftCode, normalizedCode, StringComparison.OrdinalIgnoreCase))
            {
                ShiftConfig? existing = await _repository.GetByCodeAsync(shift.BranchId, normalizedCode, cancellationToken);
                if (existing != null && existing.Id != id)
                {
                    throw new BusinessException("DUPLICATE_SHIFT_CODE", $"Mã ca '{normalizedCode}' đã tồn tại trong chi nhánh này.");
                }
            }

            shift.ShiftCode = normalizedCode;
        }

        // Kiểm tra trùng tên ca không dấu trên tất cả chi nhánh áp dụng & trùng 100% khung giờ (loại trừ chính ca đang sửa)
        List<Guid> effectiveBranchIds = ParseBranchIds(shift.BranchIds, shift.BranchId);
        List<Guid> nameCheckBranchIds = effectiveBranchIds.Count > 0 ? effectiveBranchIds : new List<Guid> { shift.BranchId };
        foreach (Guid branchIdToCheck in nameCheckBranchIds)
        {
            await EnsureNoDuplicateShiftNameAsync(branchIdToCheck, request.ShiftName, excludeShiftId: id, cancellationToken);
        }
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

    /// <summary>Bật hoặc tắt trạng thái hoạt động của cấu hình ca làm việc.</summary>
    public async Task<ShiftConfigResponse> UpdateShiftConfigStatusAsync(
        Guid id,
        UpdateShiftConfigStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ShiftConfig? shift = await _repository.GetByIdAsync(id, cancellationToken);
        if (shift == null)
        {
            throw new NotFoundException("ShiftConfig", id);
        }

        shift.IsActive = request.IsActive;
        shift.UpdatedAt = VnNow;

        _repository.Update(shift);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(shift);
    }

    /// <summary>Xóa cấu hình ca làm việc nếu chưa được sử dụng trong lịch làm việc.</summary>
    public async Task DeleteShiftConfigAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        ShiftConfig? shift = await _repository.GetByIdAsync(id, cancellationToken);
        if (shift == null)
        {
            throw new NotFoundException("ShiftConfig", id);
        }

        bool hasReferencedSchedules = await _repository.HasReferencedSchedulesAsync(id, cancellationToken);
        if (hasReferencedSchedules)
        {
            throw new BusinessException(
                "SHIFT_CONFIG_IN_USE",
                "Không thể xóa ca làm việc đang được sử dụng trong lịch làm việc. Vui lòng tắt trạng thái hoạt động (Ngừng hoạt động) thay vì xóa.");
        }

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
        string normalizedName = VietnameseTextNormalizer.NormalizeForComparison(shiftName);
        if (string.IsNullOrEmpty(normalizedName))
        {
            return;
        }

        IEnumerable<ShiftConfig> existingBranchShifts = await _repository.GetByBranchIdAsync(branchId, null, cancellationToken);
        ShiftConfig? duplicate = null;
        foreach (ShiftConfig existingShift in existingBranchShifts)
        {
            if (excludeShiftId.HasValue && existingShift.Id == excludeShiftId.Value)
            {
                continue;
            }

            if (existingShift.IsDeleted)
            {
                continue;
            }

            string existingNormalizedName = VietnameseTextNormalizer.NormalizeForComparison(existingShift.ShiftName);
            if (existingNormalizedName == normalizedName)
            {
                duplicate = existingShift;
                break;
            }
        }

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

        List<Guid> branchesToCheck = targetBranchIds
            .Where(branchId => branchId != Guid.Empty)
            .Distinct()
            .ToList();

        var branchScopes = new List<Guid?>();
        if (branchesToCheck.Count == 0)
        {
            branchScopes.Add(null);
        }
        else
        {
            foreach (Guid branchId in branchesToCheck)
            {
                branchScopes.Add(branchId);
            }
        }

        foreach (Guid? branchScope in branchScopes)
        {
            IEnumerable<ShiftConfig>? fetchedShifts = await _repository.GetByBranchIdAsync(branchScope, isActive: true, cancellationToken);
            IEnumerable<ShiftConfig> activeShifts = fetchedShifts ?? Array.Empty<ShiftConfig>();

            ShiftConfig? duplicate = null;
            foreach (ShiftConfig shift in activeShifts)
            {
                if (shift.IsDeleted || !shift.IsActive)
                {
                    continue;
                }

                if (excludeShiftId.HasValue && shift.Id == excludeShiftId.Value)
                {
                    continue;
                }

                if (shift.StartTime == startTime && shift.EndTime == endTime)
                {
                    duplicate = shift;
                    break;
                }
            }

            if (duplicate != null)
            {
                string scopeSuffix = branchScope.HasValue ? " trong chi nhánh." : ".";
                throw new BusinessException(
                    "DUPLICATE_SHIFT_TIME",
                    $"Khung giờ {startTime:hh\\:mm} - {endTime:hh\\:mm} bị trùng hoàn toàn với ca '{duplicate.ShiftName}' ({duplicate.ShiftCode}) đang hoạt động{scopeSuffix}");
            }
        }
    }

    /// <summary>Tính thời lượng ca (hỗ trợ ca vắt đêm qua 24h) và kiểm tra điều kiện 0 &lt; durationHours &lt;= 12.</summary>
    private static decimal ResolveAndValidateDuration(TimeSpan startTime, TimeSpan endTime, decimal? requestedDuration)
    {
        decimal calculatedDuration = CalculateDuration(startTime, endTime);
        decimal durationHours = requestedDuration.HasValue
            ? requestedDuration.Value
            : calculatedDuration;

        if (durationHours <= 0 || durationHours > 12 || calculatedDuration <= 0 || calculatedDuration > 12)
        {
            throw new BusinessException(
                "INVALID_SHIFT_DURATION",
                "Thời lượng ca làm việc phải lớn hơn 0 và không được vượt quá 12 giờ/ngày.");
        }

        return durationHours;
    }

    /// <summary>Tính số giờ làm việc giữa giờ bắt đầu và giờ kết thúc (hỗ trợ ca qua đêm).</summary>
    private static decimal CalculateDuration(TimeSpan startTime, TimeSpan endTime)
    {
        TimeSpan diff;
        if (endTime >= startTime)
        {
            diff = endTime - startTime;
        }
        else
        {
            // Ca vắt đêm qua ngày hôm sau
            diff = endTime + TimeSpan.FromHours(24) - startTime;
        }

        return Math.Round((decimal)diff.TotalHours, 2);
    }

    /// <summary>Tự sinh mã ca theo định dạng `CA-{TEN_KHONG_DAU}`.</summary>
    private static string GenerateShiftCode(string shiftName)
    {
        if (string.IsNullOrWhiteSpace(shiftName))
        {
            string randomSuffix = Guid.NewGuid().ToString("N")[..6].ToUpper();
            return "CA-" + randomSuffix;
        }

        var codeBuilder = new StringBuilder();
        string decomposedName = shiftName.Normalize(NormalizationForm.FormD);
        foreach (char character in decomposedName)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                codeBuilder.Append(char.ToUpperInvariant(character));
            }
            else if ((character == ' ' || character == '-' || character == '_') && codeBuilder.Length > 0 && codeBuilder[^1] != '-')
            {
                codeBuilder.Append('-');
            }
        }

        string code = codeBuilder.ToString().Trim('-');
        if (string.IsNullOrWhiteSpace(code))
        {
            string randomSuffix = Guid.NewGuid().ToString("N")[..6].ToUpper();
            return "CA-" + randomSuffix;
        }

        if (code.StartsWith("CA-"))
        {
            return code;
        }

        return $"CA-{code}";
    }

    /// <summary>Parse cột JSON `BranchIds` (có fallback tách dấu phẩy cho dữ liệu cũ) về danh sách Guid hợp lệ.</summary>
    private static List<Guid> ParseBranchIds(string? branchIdsJson, Guid primaryBranchId)
    {
        var result = new List<Guid>();
        if (!string.IsNullOrWhiteSpace(branchIdsJson))
        {
            try
            {
                List<string>? parsedStrings = JsonSerializer.Deserialize<List<string>>(branchIdsJson);
                if (parsedStrings != null)
                {
                    foreach (string rawId in parsedStrings)
                    {
                        if (Guid.TryParse(rawId, out Guid parsedGuid) && parsedGuid != Guid.Empty)
                        {
                            result.Add(parsedGuid);
                        }
                    }
                }
            }
            catch
            {
                string[] rawSegments = branchIdsJson.Split(',', StringSplitOptions.RemoveEmptyEntries);
                foreach (string segment in rawSegments)
                {
                    if (Guid.TryParse(segment.Trim(), out Guid parsedGuid) && parsedGuid != Guid.Empty)
                    {
                        result.Add(parsedGuid);
                    }
                }
            }
        }

        if (result.Count == 0 && primaryBranchId != Guid.Empty)
        {
            result.Add(primaryBranchId);
        }

        return result.Distinct().ToList();
    }

    /// <summary>Ánh xạ thực thể ShiftConfig sang DTO phản hồi chi tiết.</summary>
    private static ShiftConfigResponse MapToResponse(ShiftConfig shift)
    {
        List<Guid> branchIds = ParseBranchIds(shift.BranchIds, shift.BranchId);

        return new ShiftConfigResponse(
            shift.Id,
            shift.BranchId,
            branchIds,
            shift.ShiftCode,
            shift.ShiftName,
            shift.StartTime,
            shift.EndTime,
            shift.DurationHours,
            shift.IsCheckInNextDay,
            shift.Description,
            shift.IsActive,
            shift.CreatedAt,
            shift.UpdatedAt,
            shift.Branch?.Name,
            null
        );
    }
}
