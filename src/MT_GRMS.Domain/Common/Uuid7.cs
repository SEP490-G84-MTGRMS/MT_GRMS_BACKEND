using System.Security.Cryptography;

namespace MT_GRMS.Domain.Common;

/// <summary>
/// Bộ sinh UUIDv7 chuẩn RFC 9562 dành cho .NET 8:
/// - 48 bits đầu là Unix Timestamp tính bằng mili-giây giúp sắp xếp tuần tự theo thời gian (Time-ordered).
/// - 74 bits ngẫu nhiên bảo đảm tính độc nhất toàn cầu và bảo mật.
/// - Triệt tiêu phân mảnh chỉ mục B+Tree (Page Splits) trong MySQL (InnoDB) và SQL Server.
/// </summary>
public static class Uuid7
{
    private static readonly object SyncRoot = new();
    private static long _lastTimestamp;
    private static int _sequence;

    public static Guid NewGuid()
    {
        long timestamp;
        int sequence;

        lock (SyncRoot)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now > _lastTimestamp)
            {
                _lastTimestamp = now;
                _sequence = RandomNumberGenerator.GetInt32(0, 0x0800);
            }
            else if (++_sequence > 0x0FFF)
            {
                _lastTimestamp++;
                _sequence = 0;
            }

            timestamp = _lastTimestamp;
            sequence = _sequence;
        }

        // 1. Sinh ngẫu nhiên entropy cho phần rand_b (bytes 8..15)
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes[8..]);

        // 2. Ghi 48-bit timestamp vào 6 bytes đầu (Big-Endian)
        bytes[0] = (byte)(timestamp >> 40);
        bytes[1] = (byte)(timestamp >> 32);
        bytes[2] = (byte)(timestamp >> 24);
        bytes[3] = (byte)(timestamp >> 16);
        bytes[4] = (byte)(timestamp >> 8);
        bytes[5] = (byte)timestamp;

        // 3. Version 7 (0b0111) + 12-bit monotonic sequence (RFC 9562 Section 6.2) vào bytes 6..7
        bytes[6] = (byte)(0x70 | ((sequence >> 8) & 0x0F));
        bytes[7] = (byte)(sequence & 0xFF);

        // 4. Thiết lập Variant RFC 4122 / RFC 9562 (0b10) vào 2 bits cao của byte 8
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        // 5. Khởi tạo Guid từ bytes theo chuẩn Big-Endian để sắp xếp tuần tự cả trong cùng 1 ms
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>
    /// Sinh chuỗi UUIDv7 dạng string (ví dụ: "018f6c3a-92b1-7a54-8c01-7890abcdef12")
    /// </summary>
    public static string NewString() => NewGuid().ToString();
}
