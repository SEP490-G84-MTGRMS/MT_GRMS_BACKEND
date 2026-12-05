using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using MT_GRMS.Application.Auth;
using MT_GRMS.Infrastructure.Services;
using Xunit;

namespace MT_GRMS.UnitTests.Services;

public class RegistrationOtpStoreTests
{
    [Fact]
    public async Task RegistrationOtpStore_Lifecycle_InMemory_ShouldWork()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new RegistrationOtpStore(cache);
        var cancellationToken = CancellationToken.None;

        var email = "register@testmart.vn";
        var challengeId1 = "chal-01";
        var now = DateTime.UtcNow;

        var state1 = new RegistrationOtpState(
            ChallengeId: challengeId1,
            NormalizedEmail: email,
            OtpHash: "hash123",
            Intent: "REGISTER",
            RequestFingerprint: "fp123",
            State: RegistrationOtpStates.Pending,
            ReservedByIdempotencyKey: null,
            ExpiresAtUtc: now.AddMinutes(5),
            FailedAttempts: 0
        );

        // 1. Create first challenge
        await store.CreateAsync(state1, cancellationToken);

        // 2. GetAsync by challengeId
        var retrieved1 = await store.GetAsync(challengeId1, email, cancellationToken);
        Assert.NotNull(retrieved1);
        Assert.Equal(challengeId1, retrieved1!.ChallengeId);
        Assert.Equal(RegistrationOtpStates.Pending, retrieved1.State);

        // 3. Create second challenge for same email (cleans up previous pending)
        var challengeId2 = "chal-02";
        var state2 = new RegistrationOtpState(
            ChallengeId: challengeId2,
            NormalizedEmail: email,
            OtpHash: "hash456",
            Intent: "REGISTER",
            RequestFingerprint: "fp456",
            State: RegistrationOtpStates.Pending,
            ReservedByIdempotencyKey: null,
            ExpiresAtUtc: now.AddMinutes(5),
            FailedAttempts: 0
        );
        await store.CreateAsync(state2, cancellationToken);

        // Old challenge was removed
        var oldRetrieved = await store.GetAsync(challengeId1, email, cancellationToken);
        Assert.Null(oldRetrieved);

        // GetAsync by email without challengeId finds latest
        var byEmail = await store.GetAsync(null, email, cancellationToken);
        Assert.NotNull(byEmail);
        Assert.Equal(challengeId2, byEmail!.ChallengeId);

        // 4. TryReserveAsync:
        // Non-existent key -> false
        Assert.False(await store.TryReserveAsync("non-existent", "idem-1", now, cancellationToken));

        // Expired key -> false
        var expiredState = new RegistrationOtpState("chal-expired", "exp@test.com", "h", "I", "fp", RegistrationOtpStates.Pending, null, now.AddMinutes(-1), 0);
        await store.CreateAsync(expiredState, cancellationToken);
        Assert.False(await store.TryReserveAsync("chal-expired", "idem-1", now, cancellationToken));

        // Reserve valid key -> true
        var reserved = await store.TryReserveAsync(challengeId2, "idem-1", now, cancellationToken);
        Assert.True(reserved);

        // Reserve again with same idempotency key -> true
        Assert.True(await store.TryReserveAsync(challengeId2, "idem-1", now, cancellationToken));

        // Reserve again with different idempotency key -> false
        Assert.False(await store.TryReserveAsync(challengeId2, "idem-2", now, cancellationToken));

        // 5. ReleaseReservationAsync:
        // Release with wrong key -> still reserved
        await store.ReleaseReservationAsync(challengeId2, "wrong-idem", now, cancellationToken);
        Assert.False(await store.TryReserveAsync(challengeId2, "idem-2", now, cancellationToken));

        // Release with correct key -> becomes pending again
        await store.ReleaseReservationAsync(challengeId2, "idem-1", now, cancellationToken);
        var reReserved = await store.TryReserveAsync(challengeId2, "idem-2", now, cancellationToken);
        Assert.True(reReserved);

        // 6. ConsumeAsync:
        // Consume with correct key -> marks Consumed
        await store.ConsumeAsync(challengeId2, "idem-2", cancellationToken);
        var consumed = await store.GetAsync(challengeId2, email, cancellationToken);
        Assert.NotNull(consumed);
        Assert.Equal(RegistrationOtpStates.Consumed, consumed!.State);

        // GetAsync by email ignores Consumed
        var noneActive = await store.GetAsync(null, email, cancellationToken);
        Assert.Null(noneActive);

        // 7. IncrementFailureOrRemoveAsync:
        var challengeId3 = "chal-03";
        var state3 = new RegistrationOtpState(challengeId3, "fail@test.com", "h", "I", "fp", RegistrationOtpStates.Pending, null, now.AddMinutes(5), 0);
        await store.CreateAsync(state3, cancellationToken);

        Assert.Equal(3, await store.IncrementFailureOrRemoveAsync("missing-chal", 3, cancellationToken));

        var attempts1 = await store.IncrementFailureOrRemoveAsync(challengeId3, 3, cancellationToken);
        Assert.Equal(1, attempts1);
        var attempts2 = await store.IncrementFailureOrRemoveAsync(challengeId3, 3, cancellationToken);
        Assert.Equal(2, attempts2);
        var attempts3 = await store.IncrementFailureOrRemoveAsync(challengeId3, 3, cancellationToken);
        Assert.Equal(3, attempts3);

        // Exceeded maxAttempts, should be removed
        Assert.Null(await store.GetAsync(challengeId3, "fail@test.com", cancellationToken));

        // 8. RemoveAsync:
        var challengeId4 = "chal-04";
        var state4 = new RegistrationOtpState(challengeId4, "rem@test.com", "h", "I", "fp", RegistrationOtpStates.Pending, null, now.AddMinutes(5), 0);
        await store.CreateAsync(state4, cancellationToken);
        Assert.NotNull(await store.GetAsync(challengeId4, "rem@test.com", cancellationToken));

        await store.RemoveAsync(challengeId4, cancellationToken);
        Assert.Null(await store.GetAsync(challengeId4, "rem@test.com", cancellationToken));

        // 9. Login 2FA OTP lifecycle
        var loginState = new LoginOtpState("tok-login-1", "usr-1", "SHOP1", "123456", now.AddMinutes(5));
        await store.SetLoginOtpAsync(loginState, cancellationToken);
        Assert.Equal("123456", (await store.GetLoginOtpAsync("tok-login-1", cancellationToken))?.OtpCode);
        Assert.Equal(1, await store.IncrementLoginOtpFailureOrRemoveAsync("tok-login-1", 2, cancellationToken));
        Assert.Equal(2, await store.IncrementLoginOtpFailureOrRemoveAsync("tok-login-1", 2, cancellationToken));
        Assert.Null(await store.GetLoginOtpAsync("tok-login-1", cancellationToken));

        // 10. Two-Factor Settings OTP lifecycle (one-time take)
        var twoFaState = new TwoFactorSettingsOtpState("tok-2fa-1", "usr-1", true, "654321", now.AddMinutes(5));
        await store.SetTwoFactorSettingsOtpAsync(twoFaState, cancellationToken);
        var taken = await store.TakeTwoFactorSettingsOtpAsync("tok-2fa-1", cancellationToken);
        Assert.NotNull(taken);
        Assert.Equal("654321", taken!.OtpCode);
        Assert.Null(await store.TakeTwoFactorSettingsOtpAsync("tok-2fa-1", cancellationToken));

        // 11. Password Reset OTP lifecycle (5-minute TTL)
        var pwdState = new PasswordResetOtpState("usr-pwd-1", "hash-pwd", now.AddMinutes(5));
        await store.SetPasswordResetOtpAsync(pwdState, cancellationToken);
        Assert.Equal("hash-pwd", (await store.GetPasswordResetOtpAsync("usr-pwd-1", cancellationToken))?.OtpHash);
        Assert.Equal(1, await store.IncrementPasswordResetOtpFailureOrRemoveAsync("usr-pwd-1", 2, cancellationToken));
        Assert.Equal(2, await store.IncrementPasswordResetOtpFailureOrRemoveAsync("usr-pwd-1", 2, cancellationToken));
        Assert.Null(await store.GetPasswordResetOtpAsync("usr-pwd-1", cancellationToken));

        // 12. OTP Send Rate-Limiting in IMemoryCache
        var window = TimeSpan.FromMinutes(10);
        for (var i = 0; i < 5; i++)
        {
            Assert.True(store.TryAcquireSendSlot("rate@test.com", 5, window, now.AddSeconds(i)));
        }
        Assert.False(store.TryAcquireSendSlot("rate@test.com", 5, window, now.AddMinutes(2)));
        Assert.True(store.TryAcquireSendSlot("rate@test.com", 5, window, now.AddMinutes(11)));
    }
}
