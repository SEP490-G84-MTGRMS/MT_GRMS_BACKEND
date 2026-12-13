using MT_GRMS.Application.Branches;
using MT_GRMS.Application.Common;
using MT_GRMS.Application.HR.AttendancePolicies.Dtos;
using MT_GRMS.Domain.Entities.SaaS;
using MT_GRMS.Domain.Exceptions;

namespace MT_GRMS.Application.HR.AttendancePolicies;

public class BranchAttendancePolicyService : IBranchAttendancePolicyService
{
    private const decimal DefaultStandardDayHours = 8.00m;
    private const string DefaultConversionRulesJson =
        "[{\"id\":\"rule-1\",\"type\":\"range\",\"fromHours\":1,\"fromMinutes\":0,\"toHours\":4,\"toMinutes\":30,\"workUnits\":0.5,\"workUnitsLabel\":\"nửa công\"},{\"id\":\"rule-2\",\"type\":\"gte\",\"fromHours\":4,\"fromMinutes\":30,\"workUnits\":1,\"workUnitsLabel\":\"1 công\"}]";

    private readonly IBranchRepository _branchRepository;
    private readonly IUnitOfWork _unitOfWork;

    public BranchAttendancePolicyService(
        IBranchRepository branchRepository,
        IUnitOfWork unitOfWork)
    {
        _branchRepository = branchRepository;
        _unitOfWork = unitOfWork;
    }

    /// <summary>Lấy cấu hình chính sách chấm công theo chi nhánh hoặc trả về mặc định.</summary>
    public async Task<AttendancePolicyResponse> GetByBranchIdAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        Branch? branch = await _branchRepository.GetByIdAsync(branchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException("Branch", branchId);
        }

        if (!branch.IsAttendancePolicyCustomized)
        {
            // Trả về chính sách mặc định tiêu chuẩn nếu chi nhánh chưa từng lưu cấu hình riêng
            return new AttendancePolicyResponse(
                Id: Guid.Empty,
                BranchId: branch.Id,
                BranchName: branch.Name,
                StandardDayHours: DefaultStandardDayHours,
                IsConvertHoursToDays: true,
                ConversionRulesJson: DefaultConversionRulesJson,
                EnableLateThreshold: true,
                LateThresholdMinutes: 0,
                EnableEarlyLeaveThreshold: true,
                EarlyLeaveThresholdMinutes: 0,
                IsCustomized: false
            );
        }

        return MapToResponse(branch);
    }

    /// <summary>Tạo mới hoặc cập nhật chính sách chấm công cho chi nhánh.</summary>
    public async Task<AttendancePolicyResponse> UpsertPolicyAsync(
        Guid branchId,
        UpsertAttendancePolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        Branch? branch = await _branchRepository.GetByIdAsync(branchId, cancellationToken);
        if (branch == null)
        {
            throw new NotFoundException("Branch", branchId);
        }

        string conversionRulesJson = string.IsNullOrWhiteSpace(request.ConversionRulesJson)
            ? DefaultConversionRulesJson
            : request.ConversionRulesJson;

        ApplyPolicyToBranch(
            branch,
            request.StandardDayHours,
            request.IsConvertHoursToDays,
            conversionRulesJson,
            request.EnableLateThreshold,
            request.LateThresholdMinutes,
            request.EnableEarlyLeaveThreshold,
            request.EarlyLeaveThresholdMinutes);

        _branchRepository.Update(branch);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToResponse(branch);
    }

    /// <summary>Sao chép chính sách chấm công từ chi nhánh nguồn sang các chi nhánh đích.</summary>
    public async Task<CopyAttendancePolicyResultDto> CopyPolicyAsync(
        CopyAttendancePolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        Branch? sourceBranch = await _branchRepository.GetByIdAsync(request.SourceBranchId, cancellationToken);
        if (sourceBranch == null)
        {
            throw new NotFoundException("Branch", request.SourceBranchId);
        }

        // Lấy thông số nguồn (nếu chi nhánh nguồn chưa tùy chỉnh thì dùng bộ thông số mặc định)
        decimal standardDayHours;
        bool isConvertHoursToDays;
        string conversionRulesJson;
        bool enableLateThreshold;
        int lateThresholdMinutes;
        bool enableEarlyLeaveThreshold;
        int earlyLeaveThresholdMinutes;

        if (sourceBranch.IsAttendancePolicyCustomized)
        {
            standardDayHours = sourceBranch.StandardDayHours;
            isConvertHoursToDays = sourceBranch.IsConvertHoursToDays;
            conversionRulesJson = string.IsNullOrWhiteSpace(sourceBranch.ConversionRulesJson)
                ? DefaultConversionRulesJson
                : sourceBranch.ConversionRulesJson;
            enableLateThreshold = sourceBranch.EnableLateThreshold;
            lateThresholdMinutes = sourceBranch.LateThresholdMinutes;
            enableEarlyLeaveThreshold = sourceBranch.EnableEarlyLeaveThreshold;
            earlyLeaveThresholdMinutes = sourceBranch.EarlyLeaveThresholdMinutes;
        }
        else
        {
            standardDayHours = DefaultStandardDayHours;
            isConvertHoursToDays = true;
            conversionRulesJson = DefaultConversionRulesJson;
            enableLateThreshold = true;
            lateThresholdMinutes = 0;
            enableEarlyLeaveThreshold = true;
            earlyLeaveThresholdMinutes = 0;
        }

        var copiedTargetIds = new List<Guid>();
        List<Guid> distinctTargetBranchIds = request.TargetBranchIds.Distinct().ToList();

        foreach (Guid targetBranchId in distinctTargetBranchIds)
        {
            if (targetBranchId == request.SourceBranchId)
            {
                continue;
            }

            Branch? targetBranch = await _branchRepository.GetByIdAsync(targetBranchId, cancellationToken);
            if (targetBranch == null)
            {
                // Bỏ qua chi nhánh không tồn tại trong Tenant
                continue;
            }

            ApplyPolicyToBranch(
                targetBranch,
                standardDayHours,
                isConvertHoursToDays,
                conversionRulesJson,
                enableLateThreshold,
                lateThresholdMinutes,
                enableEarlyLeaveThreshold,
                earlyLeaveThresholdMinutes);

            _branchRepository.Update(targetBranch);
            copiedTargetIds.Add(targetBranchId);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new CopyAttendancePolicyResultDto(
            SourceBranchId: request.SourceBranchId,
            CopiedCount: copiedTargetIds.Count,
            TargetBranchIds: copiedTargetIds,
            Message: $"Đã sao chép chính sách từ {sourceBranch.Name} sang {copiedTargetIds.Count} chi nhánh thành công."
        );
    }

    // ─── Private Helpers ───

    /// <summary>Gán đồng bộ 7 thông số chính sách chấm công lên thực thể Branch và đánh dấu đã tùy chỉnh.</summary>
    private static void ApplyPolicyToBranch(
        Branch target,
        decimal standardDayHours,
        bool isConvertHoursToDays,
        string conversionRulesJson,
        bool enableLateThreshold,
        int lateThresholdMinutes,
        bool enableEarlyLeaveThreshold,
        int earlyLeaveThresholdMinutes)
    {
        target.StandardDayHours = standardDayHours;
        target.IsConvertHoursToDays = isConvertHoursToDays;
        target.ConversionRulesJson = conversionRulesJson;
        target.EnableLateThreshold = enableLateThreshold;
        target.LateThresholdMinutes = lateThresholdMinutes;
        target.EnableEarlyLeaveThreshold = enableEarlyLeaveThreshold;
        target.EarlyLeaveThresholdMinutes = earlyLeaveThresholdMinutes;
        target.IsAttendancePolicyCustomized = true;
    }

    /// <summary>Ánh xạ thông tin chính sách chấm công từ thực thể Branch sang DTO.</summary>
    private static AttendancePolicyResponse MapToResponse(Branch branch)
    {
        string conversionRulesJson = branch.ConversionRulesJson ?? DefaultConversionRulesJson;

        return new AttendancePolicyResponse(
            Id: branch.Id,
            BranchId: branch.Id,
            BranchName: branch.Name,
            StandardDayHours: branch.StandardDayHours,
            IsConvertHoursToDays: branch.IsConvertHoursToDays,
            ConversionRulesJson: conversionRulesJson,
            EnableLateThreshold: branch.EnableLateThreshold,
            LateThresholdMinutes: branch.LateThresholdMinutes,
            EnableEarlyLeaveThreshold: branch.EnableEarlyLeaveThreshold,
            EarlyLeaveThresholdMinutes: branch.EarlyLeaveThresholdMinutes,
            IsCustomized: branch.IsAttendancePolicyCustomized
        );
    }
}
