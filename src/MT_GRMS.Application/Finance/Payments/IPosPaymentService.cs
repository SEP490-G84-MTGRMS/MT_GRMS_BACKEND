using System.Threading;
using System.Threading.Tasks;
using MT_GRMS.Application.Finance.Payments.Dtos;

namespace MT_GRMS.Application.Finance.Payments;

/// <summary>
/// Service xử lý cấu hình VietQR công khai và kiểm tra trạng thái thanh toán cho màn Bán hàng POS.
/// </summary>
public interface IPosPaymentService
{
    /// <summary>Lấy thông tin tài khoản ngân hàng công khai để tạo mã VietQR (tuyệt đối không trả API Key/Secret).</summary>
    Task<PublicQrConfigResponse> GetPublicQrConfigAsync(
        PublicQrConfigQuery query,
        string? headerTenantId,
        CancellationToken cancellationToken = default);

    /// <summary>Kiểm tra trạng thái thanh toán của đơn hàng theo OrderCode phục vụ polling tại quầy POS.</summary>
    Task<OrderPaymentStatusResponse> CheckOrderPaymentStatusAsync(
        string orderCode,
        CancellationToken cancellationToken = default);
}
