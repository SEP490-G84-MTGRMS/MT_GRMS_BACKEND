using Microsoft.Extensions.Caching.Memory;
using MT_GRMS.Application.Auth;

namespace MT_GRMS.Infrastructure.Services;

public sealed class RegistrationOtpStore(IMemoryCache cache) : IRegistrationOtpStore
{
    private readonly object _sync = new();

    private static string ChallengeKey(string challengeId) => $"reg-otp:challenge:{challengeId}";
    private static string EmailKey(string normalizedEmail) => $"reg-otp:email:{normalizedEmail}";
    private static string LoginOtpKey(string tempToken) => $"login-otp:{tempToken}";
    private static string TwoFactorSettingsKey(string token) => $"2fa-settings-otp:{token}";
    private static string PasswordResetKey(string userId) => $"pwd-reset-otp:{userId}";
    private static string SendRateLimitKey(string identifier) => $"otp-send-rate:{identifier}";

    // =========================================================================
    // 1. Registration OTP
    // =========================================================================

    public Task CreateAsync(RegistrationOtpState state, CancellationToken cancellationToken)
    {
        var expiresAt = EnsureUtc(state.ExpiresAtUtc);
        lock (_sync)
        {
            if (cache.TryGetValue(EmailKey(state.NormalizedEmail), out string? oldChallengeId)
                && !string.IsNullOrWhiteSpace(oldChallengeId)
                && cache.TryGetValue(ChallengeKey(oldChallengeId), out RegistrationOtpState? oldState)
                && oldState != null
                && oldState.State != RegistrationOtpStates.Consumed)
            {
                cache.Remove(ChallengeKey(oldChallengeId));
            }

            if (expiresAt <= DateTimeOffset.UtcNow)
            {
                cache.Remove(EmailKey(state.NormalizedEmail));
                return Task.CompletedTask;
            }

            var options = new MemoryCacheEntryOptions { AbsoluteExpiration = expiresAt };
            cache.Set(ChallengeKey(state.ChallengeId), state, options);
            cache.Set(EmailKey(state.NormalizedEmail), state.ChallengeId, options);
        }

        return Task.CompletedTask;
    }

    public Task<RegistrationOtpState?> GetAsync(string? challengeId, string normalizedEmail, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(challengeId))
            {
                cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? found);
                return Task.FromResult(found);
            }

            if (cache.TryGetValue(EmailKey(normalizedEmail), out string? activeChallengeId)
                && !string.IsNullOrWhiteSpace(activeChallengeId)
                && cache.TryGetValue(ChallengeKey(activeChallengeId), out RegistrationOtpState? activeState)
                && activeState != null
                && activeState.State != RegistrationOtpStates.Consumed)
            {
                return Task.FromResult<RegistrationOtpState?>(activeState);
            }

            return Task.FromResult<RegistrationOtpState?>(null);
        }
    }

    public Task<bool> TryReserveAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? row)
                || row == null
                || row.ExpiresAtUtc <= utcNow)
            {
                return Task.FromResult(false);
            }

            if (row.State == RegistrationOtpStates.Pending
                || (row.State == RegistrationOtpStates.Reserved && row.ReservedByIdempotencyKey == idempotencyKey))
            {
                var updated = row with
                {
                    State = RegistrationOtpStates.Reserved,
                    ReservedByIdempotencyKey = idempotencyKey
                };
                SetWithExpiration(ChallengeKey(challengeId), updated, row.ExpiresAtUtc);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }
    }

    public Task ReleaseReservationAsync(string challengeId, string idempotencyKey, DateTime utcNow, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? row)
                && row != null
                && row.State == RegistrationOtpStates.Reserved
                && row.ReservedByIdempotencyKey == idempotencyKey
                && row.ExpiresAtUtc > utcNow)
            {
                var updated = row with
                {
                    State = RegistrationOtpStates.Pending,
                    ReservedByIdempotencyKey = null
                };
                SetWithExpiration(ChallengeKey(challengeId), updated, row.ExpiresAtUtc);
            }
        }

        return Task.CompletedTask;
    }

    public Task ConsumeAsync(string challengeId, string idempotencyKey, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? row)
                && row != null
                && row.State == RegistrationOtpStates.Reserved
                && row.ReservedByIdempotencyKey == idempotencyKey)
            {
                var consumed = row with { State = RegistrationOtpStates.Consumed };
                SetWithExpiration(ChallengeKey(challengeId), consumed, row.ExpiresAtUtc);

                if (cache.TryGetValue(EmailKey(row.NormalizedEmail), out string? activeId)
                    && string.Equals(activeId, challengeId, StringComparison.Ordinal))
                {
                    cache.Remove(EmailKey(row.NormalizedEmail));
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<int> IncrementFailureOrRemoveAsync(string challengeId, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? row) || row == null)
            {
                return Task.FromResult(maxAttempts);
            }

            var next = row.FailedAttempts + 1;
            if (next >= maxAttempts)
            {
                RemoveEntryUnsafe(challengeId, row.NormalizedEmail);
            }
            else
            {
                SetWithExpiration(ChallengeKey(challengeId), row with { FailedAttempts = next }, row.ExpiresAtUtc);
            }

            return Task.FromResult(next);
        }
    }

    public Task RemoveAsync(string challengeId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.TryGetValue(ChallengeKey(challengeId), out RegistrationOtpState? row);
            RemoveEntryUnsafe(challengeId, row?.NormalizedEmail);
        }

        return Task.CompletedTask;
    }

    // =========================================================================
    // 2. Login 2FA OTP
    // =========================================================================

    public Task SetLoginOtpAsync(LoginOtpState state, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            SetWithExpiration(LoginOtpKey(state.TempToken), state, state.ExpiresAtUtc);
        }
        return Task.CompletedTask;
    }

    public Task<LoginOtpState?> GetLoginOtpAsync(string tempToken, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.TryGetValue(LoginOtpKey(tempToken), out LoginOtpState? found);
            return Task.FromResult(found);
        }
    }

    public Task<int> IncrementLoginOtpFailureOrRemoveAsync(string tempToken, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var key = LoginOtpKey(tempToken);
            if (!cache.TryGetValue(key, out LoginOtpState? entry) || entry == null)
            {
                return Task.FromResult(maxAttempts);
            }

            var next = entry.FailedAttempts + 1;
            if (next >= maxAttempts)
            {
                cache.Remove(key);
            }
            else
            {
                SetWithExpiration(key, entry with { FailedAttempts = next }, entry.ExpiresAtUtc);
            }

            return Task.FromResult(next);
        }
    }

    public Task RemoveLoginOtpAsync(string tempToken, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.Remove(LoginOtpKey(tempToken));
        }
        return Task.CompletedTask;
    }

    // =========================================================================
    // 3. Two-Factor Settings OTP
    // =========================================================================

    public Task SetTwoFactorSettingsOtpAsync(TwoFactorSettingsOtpState state, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            SetWithExpiration(TwoFactorSettingsKey(state.Token), state, state.ExpiresAtUtc);
        }
        return Task.CompletedTask;
    }

    public Task<TwoFactorSettingsOtpState?> TakeTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var key = TwoFactorSettingsKey(token);
            cache.TryGetValue(key, out TwoFactorSettingsOtpState? entry);
            if (entry != null)
            {
                cache.Remove(key);
            }
            return Task.FromResult(entry);
        }
    }

    public Task RemoveTwoFactorSettingsOtpAsync(string token, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.Remove(TwoFactorSettingsKey(token));
        }
        return Task.CompletedTask;
    }

    // =========================================================================
    // 4. Password Reset OTP
    // =========================================================================

    public Task SetPasswordResetOtpAsync(PasswordResetOtpState state, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            SetWithExpiration(PasswordResetKey(state.UserId), state, state.ExpiresAtUtc);
        }
        return Task.CompletedTask;
    }

    public Task<PasswordResetOtpState?> GetPasswordResetOtpAsync(string userId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.TryGetValue(PasswordResetKey(userId), out PasswordResetOtpState? entry);
            return Task.FromResult(entry);
        }
    }

    public Task<int> IncrementPasswordResetOtpFailureOrRemoveAsync(string userId, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var key = PasswordResetKey(userId);
            if (!cache.TryGetValue(key, out PasswordResetOtpState? entry) || entry == null)
            {
                return Task.FromResult(maxAttempts);
            }

            var next = entry.FailedAttempts + 1;
            if (next >= maxAttempts)
            {
                cache.Remove(key);
            }
            else
            {
                SetWithExpiration(key, entry with { FailedAttempts = next }, entry.ExpiresAtUtc);
            }

            return Task.FromResult(next);
        }
    }

    public Task RemovePasswordResetOtpAsync(string userId, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cache.Remove(PasswordResetKey(userId));
        }
        return Task.CompletedTask;
    }

    // =========================================================================
    // 5. OTP Send Rate-Limiting
    // =========================================================================

    public bool TryAcquireSendSlot(string identifier, int maxAttempts, TimeSpan window, DateTime utcNow)
    {
        lock (_sync)
        {
            var key = SendRateLimitKey(identifier);
            if (!cache.TryGetValue(key, out Queue<DateTime>? queue) || queue == null)
            {
                queue = new Queue<DateTime>();
            }

            while (queue.Count > 0 && utcNow - queue.Peek() > window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= maxAttempts)
            {
                return false;
            }

            queue.Enqueue(utcNow);
            SetWithExpiration(key, queue, utcNow.Add(window));
            return true;
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private void RemoveEntryUnsafe(string challengeId, string? normalizedEmail)
    {
        cache.Remove(ChallengeKey(challengeId));
        if (!string.IsNullOrWhiteSpace(normalizedEmail)
            && cache.TryGetValue(EmailKey(normalizedEmail), out string? activeId)
            && string.Equals(activeId, challengeId, StringComparison.Ordinal))
        {
            cache.Remove(EmailKey(normalizedEmail));
        }
    }

    private void SetWithExpiration<T>(string key, T value, DateTime expiresAtUtc)
    {
        var expiresAt = EnsureUtc(expiresAtUtc);
        if (expiresAt <= DateTimeOffset.UtcNow)
        {
            cache.Remove(key);
            return;
        }

        cache.Set(key, value, new MemoryCacheEntryOptions { AbsoluteExpiration = expiresAt });
    }

    private static DateTimeOffset EnsureUtc(DateTime dt)
        => new(dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc));
}
