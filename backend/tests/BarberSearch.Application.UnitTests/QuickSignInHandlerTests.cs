using BarberSearch.Application.QuickSignIn;
using BarberSearch.Application.QuickSignIn.RegisterQuickSignInDevice;
using BarberSearch.Application.QuickSignIn.RevokeQuickSignInDevice;
using BarberSearch.Application.QuickSignIn.UnlockQuickSignIn;
using BarberSearch.Application.UnitTests.Fakes;
using BarberSearch.Application.Users.ChangePassword;
using BarberSearch.Application.Users.Passwords;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.RevokeQuickSignInDevice;
using BarberSearch.Contracts.QuickSignIn.UnlockQuickSignIn;
using BarberSearch.Domain;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Domain.RefreshTokens;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;
using Xunit;

namespace BarberSearch.Application.UnitTests;

/// <summary>
/// Обработчики входа по 4-значному коду: регистрация привязки, разблокировка, отзыв
/// и связанный с ними отзыв привязок при смене пароля.
/// </summary>
/// <remarks>
/// <para>
/// Часы управляемые (<see cref="FakeTimeProvider"/>), хеши — детерминированные
/// (<see cref="FakePasswordService"/>: <c>hash:открытое-значение</c>), поэтому тесты
/// проверяют решения обработчиков, а не криптографию.
/// </para>
/// <para>
/// Фейк репозитория читает копию строки: обработчик мутирует снимок, «таблица» меняется
/// только через <c>UpdateAsync</c>. Так повторяется поведение PostgreSQL, где изменение
/// видно после сохранения, а не в момент присваивания.
/// </para>
/// </remarks>
public class QuickSignInHandlerTests
{
    private const string Pepper = "pepper-0123456789abcdef0123456789";

    private const string Pin = "1234";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserId = Guid.CreateVersion7();

    private static readonly Guid OtherUserId = Guid.CreateVersion7();

    private static readonly string DeviceKey = CreateKey(0x11);

    private static readonly string OtherDeviceKey = CreateKey(0x22);

    // --- Регистрация привязки -------------------------------------------------

    [Fact]
    public async Task Register_WithInvalidPinFormat_ReturnsValidationErrorWithoutHashing()
    {
        var context = CreateRegisterContext();

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                Guid.CreateVersion7(),
                DeviceKey,
                "123",
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.QuickSignIn.PinFormat, error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("pin", error.InvalidField);

        // Кривой формат не доходит ни до PBKDF2, ни до транзакции.
        Assert.Equal(0, context.Passwords.HashCallCount);
        Assert.Empty(context.Devices.Items);
        Assert.Equal(0, context.Devices.LockCalls);
    }

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("not-base64-key")]
    public async Task Register_WithMalformedDeviceKey_ReturnsFormatError(string deviceKey)
    {
        var context = CreateRegisterContext();

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                Guid.CreateVersion7(),
                deviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.QuickSignIn.DeviceKeyFormat, error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.Equal("deviceKey", error.InvalidField);
        Assert.Equal(0, context.Passwords.HashCallCount);
        Assert.Empty(context.Devices.Items);
    }

    [Fact]
    public async Task Register_WithFiveActiveDevices_ReturnsDeviceLimitConflict()
    {
        var context = CreateRegisterContext();

        for (var index = 0; index < Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES; index++)
        {
            context.Devices.Seed(CreateDevice(
                UserId,
                Guid.CreateVersion7(),
                CreateKey((byte)(index + 1))));
        }

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                Guid.CreateVersion7(),
                DeviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.QuickSignIn.DeviceLimit, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Equal(Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES, context.Devices.Items.Count);
        Assert.Equal(0, context.Devices.AddCalls);
        Assert.Equal(1, context.Devices.LockCalls);
    }

    [Fact]
    public async Task Register_WithDeviceIdOwnedByAnotherUser_ReturnsDeviceTakenConflict()
    {
        var context = CreateRegisterContext();
        var deviceId = Guid.CreateVersion7();
        context.Devices.Seed(CreateDevice(OtherUserId, deviceId));

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                deviceId,
                DeviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.QuickSignIn.DeviceTaken, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
        Assert.Single(context.Devices.Items);
        Assert.Equal(0, context.Devices.AddCalls);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Register_WithValidData_CreatesOneActiveRowWithHashedCredentials()
    {
        var context = CreateRegisterContext();
        var deviceId = Guid.CreateVersion7();

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                deviceId,
                DeviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(deviceId, result.Value.DeviceId);

        var stored = Assert.Single(context.Devices.Items);
        Assert.Equal(UserId, stored.UserId);
        Assert.Equal(deviceId, stored.DeviceId);
        Assert.Equal($"hash:{DeviceKey}", stored.DeviceKeyHash);

        // В таблице лежит хеш пары «код + перец», а не открытый код.
        Assert.Equal($"hash:{Pin}{Pepper}", stored.PinHash);
        Assert.NotEqual(Pin, stored.PinHash);

        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(Now, stored.LastUsedAt);
        Assert.Equal(1, context.Devices.AddCalls);
        Assert.Equal(1, context.Devices.LockCalls);
    }

    [Fact]
    public async Task Register_ForSameUserAndDevice_ReplacesCredentialsWithoutTouchingTheLimit()
    {
        var context = CreateRegisterContext();
        var deviceId = Guid.CreateVersion7();

        // Пять живых привязок: повторная регистрация одной из них не просит шестой слот.
        for (var index = 0; index < Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES; index++)
        {
            var slotDeviceId = index == 0 ? deviceId : Guid.CreateVersion7();
            var device = CreateDevice(
                UserId,
                slotDeviceId,
                CreateKey((byte)(index + 1)),
                pin: "0000");

            Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
            Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);

            context.Devices.Seed(device);
        }

        var existing = context.Devices.Find(deviceId)!;
        var id = existing.Id;
        var createdAt = existing.CreatedAt;

        context.Clock.UtcNow = Now.AddMinutes(30);

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                deviceId,
                DeviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(deviceId, result.Value.DeviceId);
        Assert.Equal(Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES, context.Devices.Items.Count);
        Assert.Equal(0, context.Devices.AddCalls);
        Assert.Equal(1, context.Devices.UpdateCalls);

        var stored = context.Devices.Find(deviceId)!;
        Assert.Equal(id, stored.Id);
        Assert.Equal(createdAt, stored.CreatedAt);
        Assert.Equal($"hash:{DeviceKey}", stored.DeviceKeyHash);
        Assert.Equal($"hash:{Pin}{Pepper}", stored.PinHash);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(context.Clock.UtcNow, stored.LastUsedAt);
    }

    [Fact]
    public async Task Register_ForRevokedDeviceWithFiveActiveBindings_ReturnsDeviceLimitConflict()
    {
        var context = CreateRegisterContext();
        var revokedDeviceId = Guid.CreateVersion7();

        // Пять живых привязок уже занимают все слоты.
        for (var index = 0; index < Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES; index++)
        {
            context.Devices.Seed(CreateDevice(
                UserId,
                Guid.CreateVersion7(),
                CreateKey((byte)(index + 1))));
        }

        // «Оживление» отозванной привязки заняло бы шестой активный слот.
        var revokedDevice = CreateDevice(
            UserId,
            revokedDeviceId,
            OtherDeviceKey,
            pin: "0000");
        Assert.True(revokedDevice.Revoke(Now.AddMinutes(-1)).IsSuccess);
        context.Devices.Seed(revokedDevice);

        var result = await context.Handler.Handle(
            new RegisterQuickSignInDeviceCommand(new RegisterQuickSignInDeviceRequest(
                revokedDeviceId,
                DeviceKey,
                Pin,
                null,
                null)),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.QuickSignIn.DeviceLimit, error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);

        // Строка осталась отозванной: ни ключ, ни код, ни счётчик не изменились.
        var stored = context.Devices.Find(revokedDeviceId)!;
        Assert.True(stored.IsRevoked);
        Assert.Equal(Now.AddMinutes(-1), stored.RevokedAt);
        Assert.Equal($"hash:{OtherDeviceKey}", stored.DeviceKeyHash);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(0, context.Devices.AddCalls);
        Assert.Equal(0, context.Devices.UpdateCalls);

        Assert.Equal(
            Constants.MAX_ACTIVE_QUICK_SIGN_IN_DEVICES,
            context.Devices.Items.Count(device => !device.IsRevoked));
    }

    // --- Разблокировка --------------------------------------------------------

    [Fact]
    public async Task Unlock_ForUnknownDevice_ReturnsInvalidWithoutAttemptsLeft()
    {
        var context = CreateUnlockContext();

        var result = await UnlockAsync(context, Guid.CreateVersion7(), DeviceKey, Pin);

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Invalid, result.Value.Status);
        Assert.Null(result.Value.AttemptsLeft);
        Assert.Null(result.Value.User);

        // Время ответа не выдаёт существование привязки: обе проверки — фиктивные.
        Assert.Equal(2, context.Passwords.VerifyDummyCallCount);
        Assert.Empty(context.Devices.Items);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_WithWrongDeviceKey_ReturnsInvalidAndKeepsTheCounter()
    {
        var context = CreateUnlockContext();
        var device = CreateDevice(context.User.Id);
        context.Devices.Seed(device);

        var result = await UnlockAsync(context, device.DeviceId, OtherDeviceKey, Pin);

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Invalid, result.Value.Status);
        Assert.Null(result.Value.AttemptsLeft);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_WithWrongPin_ConsumesAttemptsAndRevokesOnTheThird()
    {
        var context = CreateUnlockContext();
        var device = CreateDevice(context.User.Id);
        context.Devices.Seed(device);

        var first = await UnlockAsync(context, device.DeviceId, DeviceKey, "0000");
        Assert.True(first.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.WrongPin, first.Value.Status);
        Assert.Equal(2, first.Value.AttemptsLeft);

        var second = await UnlockAsync(context, device.DeviceId, DeviceKey, "0000");
        Assert.True(second.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.WrongPin, second.Value.Status);
        Assert.Equal(1, second.Value.AttemptsLeft);

        var third = await UnlockAsync(context, device.DeviceId, DeviceKey, "0000");
        Assert.True(third.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Revoked, third.Value.Status);
        Assert.Null(third.Value.AttemptsLeft);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(Constants.MAX_QUICK_SIGN_IN_ATTEMPTS, stored.FailedAttempts);
        Assert.Equal(Now, stored.RevokedAt);
        Assert.True(stored.IsRevoked);
        Assert.Equal(3, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_WithCorrectPinAfterFailures_ResetsCounterAndSucceeds()
    {
        var context = CreateUnlockContext();
        var device = CreateDevice(context.User.Id);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        context.Devices.Seed(device);

        context.Clock.UtcNow = Now.AddMinutes(5);

        var result = await UnlockAsync(context, device.DeviceId, DeviceKey, Pin);

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Success, result.Value.Status);
        Assert.Null(result.Value.AttemptsLeft);
        Assert.NotNull(result.Value.User);
        Assert.Equal(context.User.Id, result.Value.User!.Id);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(context.Clock.UtcNow, stored.LastUsedAt);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(1, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_ForRevokedBinding_ReturnsRevokedWithoutConsumingAttempt()
    {
        var context = CreateUnlockContext();
        var device = CreateDevice(context.User.Id);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        Assert.True(device.Revoke(Now.AddMinutes(1)).IsSuccess);
        context.Devices.Seed(device);

        var result = await UnlockAsync(context, device.DeviceId, DeviceKey, Pin);

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Revoked, result.Value.Status);
        Assert.Null(result.Value.AttemptsLeft);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(1, stored.FailedAttempts);
        Assert.Equal(Now.AddMinutes(1), stored.RevokedAt);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_ForInactiveUser_ReturnsInactiveFailureAndKeepsTheBinding()
    {
        var user = CreateActiveUser();
        Assert.True(user.Deactivate().IsSuccess);

        var context = CreateUnlockContext(user);
        var device = CreateDevice(user.Id);
        Assert.True(device.RegisterFailedAttempt(Now).IsSuccess);
        context.Devices.Seed(device);

        var result = await UnlockAsync(context, device.DeviceId, DeviceKey, Pin);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("auth.login.inactive", error.Code);
        Assert.Equal(ErrorType.UNAUTHORIZED, error.Type);

        // Аккаунт не «использовал» привязку: ни счётчик, ни last_used_at не меняются.
        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(1, stored.FailedAttempts);
        Assert.Equal(Now, stored.LastUsedAt);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_WhenEmailVerificationDeadlineExpired_ReturnsFailureAndKeepsTheBinding()
    {
        var deadline = Now.AddDays(3);
        var user = CreateActiveUser(deadline);
        var context = CreateUnlockContext(user);
        var device = CreateDevice(user.Id);
        context.Devices.Seed(device);
        context.Clock.UtcNow = deadline;

        var result = await UnlockAsync(context, device.DeviceId, DeviceKey, Pin);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal(ApiErrorCodes.Auth.EmailVerificationExpired, error.Code);
        Assert.Equal(ErrorType.UNAUTHORIZED, error.Type);

        // Аккаунт не «использовал» привязку: ни счётчик, ни last_used_at не меняются.
        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Equal(Now, stored.LastUsedAt);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Unlock_AfterEmailConfirmed_SucceedsEvenAfterTheOldDeadline()
    {
        var deadline = Now.AddDays(3);
        var user = CreateActiveUser(deadline);
        var context = CreateUnlockContext(user);
        var device = CreateDevice(user.Id);
        context.Devices.Seed(device);
        Assert.True(user.MarkEmailAsVerified().IsSuccess);
        context.Clock.UtcNow = deadline.AddDays(1);

        var result = await UnlockAsync(context, device.DeviceId, DeviceKey, Pin);

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.Success, result.Value.Status);
        Assert.Equal(user.Id, result.Value.User!.Id);
    }

    [Fact]
    public async Task Unlock_DoesNotWriteThePinToTheLog()
    {
        var context = CreateUnlockContext();

        // Идентификатор устройства фиксирован: в сообщениях нет случайных цифр,
        // по которым можно было бы принять GUID за утёкший PIN.
        var deviceId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var device = CreateDevice(context.User.Id, deviceId, pin: "9999");
        context.Devices.Seed(device);

        var result = await UnlockAsync(context, deviceId, DeviceKey, "1234");

        Assert.True(result.IsSuccess);
        Assert.Equal(QuickSignInUnlockStatus.WrongPin, result.Value.Status);
        Assert.Equal(2, result.Value.AttemptsLeft);
        Assert.NotEmpty(context.Logger.Messages);
        Assert.DoesNotContain(
            context.Logger.Messages,
            message => message.Contains("1234", StringComparison.Ordinal));
        Assert.DoesNotContain(
            context.Logger.Messages,
            message => message.Contains("9999", StringComparison.Ordinal));
    }

    // --- Отзыв привязки -------------------------------------------------------

    [Fact]
    public async Task Revoke_ForUnknownDevice_Succeeds()
    {
        var context = CreateRevokeContext();

        var result = await context.Handler.Handle(
            new RevokeQuickSignInDeviceCommand(new RevokeQuickSignInDeviceRequest(
                Guid.CreateVersion7(),
                DeviceKey)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(context.Devices.Items);
    }

    [Fact]
    public async Task Revoke_WithWrongDeviceKey_SucceedsWithoutRevoking()
    {
        var context = CreateRevokeContext();
        var device = CreateDevice(UserId);
        context.Devices.Seed(device);

        var result = await context.Handler.Handle(
            new RevokeQuickSignInDeviceCommand(new RevokeQuickSignInDeviceRequest(
                device.DeviceId,
                OtherDeviceKey)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.False(stored.IsRevoked);
        Assert.Equal(0, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Revoke_WithOwnDeviceKey_RevokesOnceAndIsIdempotent()
    {
        var context = CreateRevokeContext();
        var device = CreateDevice(UserId);
        context.Devices.Seed(device);

        var first = await context.Handler.Handle(
            new RevokeQuickSignInDeviceCommand(new RevokeQuickSignInDeviceRequest(
                device.DeviceId,
                DeviceKey)),
            CancellationToken.None);

        Assert.True(first.IsSuccess);

        var revoked = context.Devices.Find(device.DeviceId)!;
        Assert.True(revoked.IsRevoked);
        Assert.Equal(Now, revoked.RevokedAt);
        Assert.Equal(1, context.Devices.UpdateCalls);

        var second = await context.Handler.Handle(
            new RevokeQuickSignInDeviceCommand(new RevokeQuickSignInDeviceRequest(
                device.DeviceId,
                DeviceKey)),
            CancellationToken.None);

        Assert.True(second.IsSuccess);

        var unchanged = context.Devices.Find(device.DeviceId)!;
        Assert.Equal(Now, unchanged.RevokedAt);
        Assert.Equal(1, context.Devices.UpdateCalls);
    }

    [Fact]
    public async Task Revoke_WithBrokenBase64_SucceedsWithoutTouchingTheBinding()
    {
        var context = CreateRevokeContext();
        var device = CreateDevice(UserId);
        context.Devices.Seed(device);

        var result = await context.Handler.Handle(
            new RevokeQuickSignInDeviceCommand(new RevokeQuickSignInDeviceRequest(
                device.DeviceId,
                "not-base64!!")),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var stored = context.Devices.Find(device.DeviceId)!;
        Assert.False(stored.IsRevoked);
        Assert.Equal(0, context.Devices.UpdateCalls);

        // Битый ключ разбирать нечего: транзакция даже не открывается.
        Assert.Equal(0, context.UnitOfWork.CommitCount);
    }

    // --- Смена пароля ---------------------------------------------------------

    [Fact]
    public async Task ChangePassword_RevokesAllQuickSignInDevicesInTheTransaction()
    {
        var context = await CreateChangePasswordContextAsync();

        var result = await context.Handler.Handle(
            new ChangePasswordCommand(context.User.Id, "password", "new-password"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, context.Devices.RevokeAllCalls);
        Assert.True(context.Devices.RevokeAllInTransaction);

        Assert.True(Assert.Single(context.Devices.Items).IsRevoked);
        Assert.All(context.Tokens.Tokens, token => Assert.True(token.IsRevoked));
        Assert.Equal(1, context.UnitOfWork.CommitCount);
    }

    [Fact]
    public async Task ChangePassword_WhenDeviceRevocationFails_RollsBackPasswordAndTokens()
    {
        var context = await CreateChangePasswordContextAsync();
        context.Devices.RevokeAllBehavior = (_, _) => UnitResult.Failure<Failure>(new Failure(
            Error.Failure(
                "quickSignIn.device.revokeAll.database",
                "Simulated revocation failure.")));

        var result = await context.Handler.Handle(
            new ChangePasswordCommand(context.User.Id, "password", "new-password"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(1, context.Devices.RevokeAllCalls);
        Assert.True(context.Devices.RevokeAllInTransaction);
        Assert.Equal(1, context.UnitOfWork.RollbackCount);

        var storedUser = (await context.Users.GetByIdAsync(context.User.Id)).Value;
        Assert.Equal("hash:password", storedUser.PasswordHash);
        Assert.All(context.Tokens.Tokens, token => Assert.False(token.IsRevoked));
        Assert.False(Assert.Single(context.Devices.Items).IsRevoked);
    }

    // --- Контексты тестов -----------------------------------------------------

    private static RegisterContext CreateRegisterContext()
    {
        var devices = new FakeQuickSignInDeviceRepository();
        var passwords = new FakePasswordService();
        var clock = new FakeTimeProvider(Now);
        var unitOfWork = new FakeUnitOfWork(devices);

        var handler = new RegisterQuickSignInDeviceHandler(
            devices,
            passwords,
            new PinPepper(Pepper),
            new FakeCurrentUser(UserId),
            unitOfWork,
            clock);

        return new RegisterContext(handler, devices, passwords, clock, unitOfWork);
    }

    private static UnlockContext CreateUnlockContext(User? user = null)
    {
        var account = user ?? CreateActiveUser();

        var users = new FakeUserRepository();
        users.Add(account);

        var devices = new FakeQuickSignInDeviceRepository();
        var passwords = new FakePasswordService();
        var clock = new FakeTimeProvider(Now);
        var unitOfWork = new FakeUnitOfWork(users, devices);
        var logger = new RecordingLogger<UnlockQuickSignInHandler>();

        var handler = new UnlockQuickSignInHandler(
            devices,
            users,
            passwords,
            new PinPepper(Pepper),
            unitOfWork,
            clock,
            logger);

        return new UnlockContext(
            handler,
            devices,
            users,
            passwords,
            clock,
            unitOfWork,
            logger,
            account);
    }

    private static RevokeContext CreateRevokeContext()
    {
        var devices = new FakeQuickSignInDeviceRepository();
        var passwords = new FakePasswordService();
        var clock = new FakeTimeProvider(Now);
        var unitOfWork = new FakeUnitOfWork(devices);
        var logger = new RecordingLogger<RevokeQuickSignInDeviceHandler>();

        var handler = new RevokeQuickSignInDeviceHandler(
            devices,
            passwords,
            unitOfWork,
            clock,
            logger);

        return new RevokeContext(handler, devices, passwords, clock, unitOfWork);
    }

    private static async Task<ChangePasswordContext> CreateChangePasswordContextAsync()
    {
        var user = CreateActiveUser();

        var users = new FakeUserRepository();
        users.Add(user);

        var tokens = new FakeRefreshTokenRepository();
        var devices = new FakeQuickSignInDeviceRepository();
        devices.Seed(CreateDevice(user.Id));

        var token = RefreshToken.Create(
            user.Id,
            new string('a', RefreshToken.HASH_LENGTH),
            Now.AddDays(RefreshToken.MIN_LIFETIME_DAYS),
            Now).Value;

        await tokens.AddAsync(token, CancellationToken.None);

        var unitOfWork = new FakeUnitOfWork(users, tokens, devices);

        // Оба фейка должны уметь ответить, были ли они вызваны внутри транзакции.
        tokens.IsInTransaction = () => unitOfWork.IsInTransaction;
        devices.IsInTransaction = () => unitOfWork.IsInTransaction;

        var passwords = new FakePasswordService();
        var clock = new FakeTimeProvider(Now);

        var handler = new ChangePasswordHandler(
            users,
            passwords,
            new PasswordPolicy(),
            tokens,
            devices,
            unitOfWork,
            clock,
            NullLogger<ChangePasswordHandler>.Instance);

        return new ChangePasswordContext(user, users, tokens, devices, unitOfWork, passwords, handler);
    }

    private static Task<Result<QuickSignInUnlockOutcome, Failure>> UnlockAsync(
        UnlockContext context,
        Guid deviceId,
        string deviceKey,
        string pin)
        => context.Handler.Handle(
            new UnlockQuickSignInCommand(new QuickSignInUnlockRequest(deviceId, deviceKey, pin)),
            CancellationToken.None);

    /// <summary>
    /// Строит живую привязку с хешами в формате <see cref="FakePasswordService"/>.
    /// </summary>
    private static QuickSignInDevice CreateDevice(
        Guid? userId = null,
        Guid? deviceId = null,
        string? deviceKey = null,
        string? pin = null,
        DateTimeOffset? now = null)
        => QuickSignInDevice.Create(
            userId ?? UserId,
            deviceId ?? Guid.CreateVersion7(),
            $"hash:{deviceKey ?? DeviceKey}",
            $"hash:{(pin ?? Pin)}{Pepper}",
            now ?? Now).Value;

    private static User CreateActiveUser(DateTimeOffset? emailVerificationDeadline = null)
        => User.Create(
            $"user-{Guid.NewGuid():N}@example.com",
            "hash:password",
            "Ivan",
            "Petrov",
            emailVerificationDeadline: emailVerificationDeadline).Value;

    /// <summary>
    /// Ключ устройства ровно из <see cref="Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES"/> байт.
    /// </summary>
    private static string CreateKey(byte value)
    {
        var bytes = new byte[Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES];

        Array.Fill(bytes, value);

        return Convert.ToBase64String(bytes);
    }

    private sealed record RegisterContext(
        RegisterQuickSignInDeviceHandler Handler,
        FakeQuickSignInDeviceRepository Devices,
        FakePasswordService Passwords,
        FakeTimeProvider Clock,
        FakeUnitOfWork UnitOfWork);

    private sealed record UnlockContext(
        UnlockQuickSignInHandler Handler,
        FakeQuickSignInDeviceRepository Devices,
        FakeUserRepository Users,
        FakePasswordService Passwords,
        FakeTimeProvider Clock,
        FakeUnitOfWork UnitOfWork,
        RecordingLogger<UnlockQuickSignInHandler> Logger,
        User User);

    private sealed record RevokeContext(
        RevokeQuickSignInDeviceHandler Handler,
        FakeQuickSignInDeviceRepository Devices,
        FakePasswordService Passwords,
        FakeTimeProvider Clock,
        FakeUnitOfWork UnitOfWork);

    private sealed record ChangePasswordContext(
        User User,
        FakeUserRepository Users,
        FakeRefreshTokenRepository Tokens,
        FakeQuickSignInDeviceRepository Devices,
        FakeUnitOfWork UnitOfWork,
        FakePasswordService Passwords,
        ChangePasswordHandler Handler);
}
