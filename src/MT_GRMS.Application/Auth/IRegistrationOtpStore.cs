using System.Collections.Concurrent;

namespace MT_GRMS.Application.Auth;

public static class RegistrationOtpStates
{
    public const string Pending = "Pending";
    public const string Reserved = "Reserved";
    public const string Consumed = "Consumed";
}

public sealed record RegistrationOtpState(
    string ChallengeId,
    string NormalizedEmail,
    string OtpHash,
    string Intent,
    string RequestFingerprint,
    string State,
    string? ReservedByIdempotencyKey,
    DateTime ExpiresAtUtc,
    int FailedAttempts);

public sealed record LoginOtpState(
    string TempToken,
    string UserId,
    string? TenantCode,
    string OtpCode,
    DateTime ExpiresAtUtc,
    int FailedAttempts = 0);

public sealed record TwoFactorSettingsOtpState(
    string Token,
    string UserId,
    bool Enabled,
    string OtpCode,
    DateTime ExpiresAtUtc);

public sealed record PasswordResetOtpState(
    string UserId,
    string OtpHash,
    DateTime ExpiresAtUtc,
    int FailedAttempts = 0);

public interface IRegistrationOtpStore
{
    // 1. Registration OTP
    Task CreateAsync(RegistrationOtpState state, CancellationToken cancellationToken);
    Task<RegistrationOtpState?> GetAsync(string? challengeId, string normalizedEmail, CancellationToken cancellationToken);
    Task<bool> TryReserveAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken);
    Task ReleaseReservationAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken);
    Task ConsumeAsync(string challengeId, string idempotencyKey, CancellationToken cancellationToken);
    Task<int> IncrementFailureOrRemoveAsync(string challengeId, int maxAttempts, CancellationToken cancellationToken);
    Task RemoveAsync(string challengeId, CancellationToken cancellationToken);

    // 2. Login 2FA OTP
    Task SetLoginOtpAsync(LoginOtpState state, CancellationToken cancellationToken);
    Task<LoginOtpState?> GetLoginOtpAsync(string tempToken, CancellationToken cancellationToken);
    Task<int> IncrementLoginOtpFailureOrRemoveAsync(string tempToken, int maxAttempts, CancellationToken cancellationToken);
    Task RemoveLoginOtpAsync(string tempToken, CancellationToken cancellationToken);

    // 3. Two-Factor Settings OTP
    Task SetTwoFactorSettingsOtpAsync(TwoFactorSettingsOtpState state, CancellationToken cancellationToken);
    Task<TwoFactorSettingsOtpState?> TakeTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken);
    Task RemoveTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken);

    // 4. Password Reset OTP
    Task SetPasswordResetOtpAsync(PasswordResetOtpState state, CancellationToken cancellationToken);
    Task<PasswordResetOtpState?> GetPasswordResetOtpAsync(string userId, CancellationToken cancellationToken);
    Task<int> IncrementPasswordResetOtpFailureOrRemoveAsync(string userId, int maxAttempts, CancellationToken cancellationToken);
    Task RemovePasswordResetOtpAsync(string userId, CancellationToken cancellationToken);

    // 5. OTP Send Rate-Limiting
    bool TryAcquireSendSlot(string identifier, int maxAttempts, TimeSpan window, DateTime utcNow);
}

/// <summary>
/// Fallback in-memory OTP store cho trường hợp unit test khởi tạo AuthService trực tiếp mà không qua DI.
/// Trong runtime thực tế, DI luôn inject RegistrationOtpStore sử dụng IMemoryCache.
/// </summary>
internal sealed class FallbackInMemoryOtpStore : IRegistrationOtpStore
{
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, RegistrationOtpState> _reg = new();
    private readonly ConcurrentDictionary<string, LoginOtpState> _login = new();
    private readonly ConcurrentDictionary<string, TwoFactorSettingsOtpState> _twoFa = new();
    private readonly ConcurrentDictionary<string, PasswordResetOtpState> _pwdReset = new();
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _sendWindows = new();

    public Task CreateAsync(RegistrationOtpState state, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            foreach (var oldKey in _reg.Where(kvp =>
                         kvp.Value.NormalizedEmail == state.NormalizedEmail &&
                         kvp.Value.State != RegistrationOtpStates.Consumed).Select(kvp => kvp.Key).ToList())
            {
                _reg.TryRemove(oldKey, out _);
            }

            if (state.ExpiresAtUtc > DateTime.UtcNow)
            {
                _reg[state.ChallengeId] = state;
            }
        }
        return Task.CompletedTask;
    }

    public Task<RegistrationOtpState?> GetAsync(string? challengeId, string normalizedEmail, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(challengeId))
            {
                if (_reg.TryGetValue(challengeId, out var found) && found.ExpiresAtUtc > DateTime.UtcNow)
                    return Task.FromResult<RegistrationOtpState?>(found);
                _reg.TryRemove(challengeId, out _);
                return Task.FromResult<RegistrationOtpState?>(null);
            }

            var active = _reg.Values
                .Where(x => x.NormalizedEmail == normalizedEmail && x.State != RegistrationOtpStates.Consumed && x.ExpiresAtUtc > DateTime.UtcNow)
                .OrderByDescending(x => x.ExpiresAtUtc)
                .FirstOrDefault();
            return Task.FromResult(active);
        }
    }

    public Task<bool> TryReserveAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_reg.TryGetValue(challengeId, out var row) || row.ExpiresAtUtc <= utcNow)
                return Task.FromResult(false);

            if (row.State == RegistrationOtpStates.Pending ||
                (row.State == RegistrationOtpStates.Reserved && row.ReservedByIdempotencyKey == idempotencyKey))
            {
                _reg[challengeId] = row with { State = RegistrationOtpStates.Reserved, ReservedByIdempotencyKey = idempotencyKey };
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }
    }

    public Task ReleaseReservationAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_reg.TryGetValue(challengeId, out var row) &&
                row.State == RegistrationOtpStates.Reserved &&
                row.ReservedByIdempotencyKey == idempotencyKey &&
                row.ExpiresAtUtc > utcNow)
            {
                _reg[challengeId] = row with { State = RegistrationOtpStates.Pending, ReservedByIdempotencyKey = null };
            }
        }
        return Task.CompletedTask;
    }

    public Task ConsumeAsync(string challengeId, string idempotencyKey, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_reg.TryGetValue(challengeId, out var row) &&
                row.State == RegistrationOtpStates.Reserved &&
                row.ReservedByIdempotencyKey == idempotencyKey)
            {
                _reg[challengeId] = row with { State = RegistrationOtpStates.Consumed };
            }
        }
        return Task.CompletedTask;
    }

    public Task<int> IncrementFailureOrRemoveAsync(string challengeId, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_reg.TryGetValue(challengeId, out var row)) return Task.FromResult(maxAttempts);
            var next = row.FailedAttempts + 1;
            if (next >= maxAttempts) _reg.TryRemove(challengeId, out _);
            else _reg[challengeId] = row with { FailedAttempts = next };
            return Task.FromResult(next);
        }
    }

    public Task RemoveAsync(string challengeId, CancellationToken cancellationToken)
    {
        _reg.TryRemove(challengeId, out _);
        return Task.CompletedTask;
    }

    public Task SetLoginOtpAsync(LoginOtpState state, CancellationToken cancellationToken)
    {
        if (state.ExpiresAtUtc > DateTime.UtcNow) _login[state.TempToken] = state;
        else _login.TryRemove(state.TempToken, out _);
        return Task.CompletedTask;
    }

    public Task<LoginOtpState?> GetLoginOtpAsync(string tempToken, CancellationToken cancellationToken)
    {
        if (_login.TryGetValue(tempToken, out var entry) && entry.ExpiresAtUtc > DateTime.UtcNow)
            return Task.FromResult<LoginOtpState?>(entry);
        _login.TryRemove(tempToken, out _);
        return Task.FromResult<LoginOtpState?>(null);
    }

    public Task<int> IncrementLoginOtpFailureOrRemoveAsync(string tempToken, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_login.TryGetValue(tempToken, out var entry)) return Task.FromResult(maxAttempts);
            var next = entry.FailedAttempts + 1;
            if (next >= maxAttempts) _login.TryRemove(tempToken, out _);
            else _login[tempToken] = entry with { FailedAttempts = next };
            return Task.FromResult(next);
        }
    }

    public Task RemoveLoginOtpAsync(string tempToken, CancellationToken cancellationToken)
    {
        _login.TryRemove(tempToken, out _);
        return Task.CompletedTask;
    }

    public Task SetTwoFactorSettingsOtpAsync(TwoFactorSettingsOtpState state, CancellationToken cancellationToken)
    {
        if (state.ExpiresAtUtc > DateTime.UtcNow) _twoFa[state.Token] = state;
        else _twoFa.TryRemove(state.Token, out _);
        return Task.CompletedTask;
    }

    public Task<TwoFactorSettingsOtpState?> TakeTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken)
    {
        if (_twoFa.TryRemove(token, out var entry) && entry.ExpiresAtUtc > DateTime.UtcNow)
            return Task.FromResult<TwoFactorSettingsOtpState?>(entry);
        return Task.FromResult<TwoFactorSettingsOtpState?>(null);
    }

    public Task RemoveTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken)
    {
        _twoFa.TryRemove(token, out _);
        return Task.CompletedTask;
    }

    public Task SetPasswordResetOtpAsync(PasswordResetOtpState state, CancellationToken cancellationToken)
    {
        if (state.ExpiresAtUtc > DateTime.UtcNow) _pwdReset[state.UserId] = state;
        else _pwdReset.TryRemove(state.UserId, out _);
        return Task.CompletedTask;
    }

    public Task<PasswordResetOtpState?> GetPasswordResetOtpAsync(string userId, CancellationToken cancellationToken)
    {
        if (_pwdReset.TryGetValue(userId, out var entry) && entry.ExpiresAtUtc > DateTime.UtcNow)
            return Task.FromResult<PasswordResetOtpState?>(entry);
        _pwdReset.TryRemove(userId, out _);
        return Task.FromResult<PasswordResetOtpState?>(null);
    }

    public Task<int> IncrementPasswordResetOtpFailureOrRemoveAsync(string userId, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_pwdReset.TryGetValue(userId, out var entry)) return Task.FromResult(maxAttempts);
            var next = entry.FailedAttempts + 1;
            if (next >= maxAttempts) _pwdReset.TryRemove(userId, out _);
            else _pwdReset[userId] = entry with { FailedAttempts = next };
            return Task.FromResult(next);
        }
    }

    public Task RemovePasswordResetOtpAsync(string userId, CancellationToken cancellationToken)
    {
        _pwdReset.TryRemove(userId, out _);
        return Task.CompletedTask;
    }

    public bool TryAcquireSendSlot(string identifier, int maxAttempts, TimeSpan window, DateTime utcNow)
    {
        var queue = _sendWindows.GetOrAdd(identifier, _ => new Queue<DateTime>());
        lock (queue)
        {
            while (queue.Count > 0 && utcNow - queue.Peek() > window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= maxAttempts)
            {
                return false;
            }

            queue.Enqueue(utcNow);
            return true;
        }
    }
}
