using System.Reflection;
using BarberSearch.Application.QuickSignIn;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.QuickSignIn;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IQuickSignInDeviceRepository"/> для тестов обработчиков.
/// </summary>
/// <remarks>
/// <para>
/// Чтение возвращает копию строки: обработчик мутирует снимок, а «таблица» меняется только
/// через <see cref="AddAsync"/> / <see cref="UpdateAsync"/>. Так повторяется поведение
/// PostgreSQL, где изменение видно в базе после сохранения, а не в момент присваивания.
/// </para>
/// <para>
/// Фейк — участник фейковой транзакции: снимок списка откатывается при <c>Failure</c>,
/// поэтому тест смены пароля проверяет, что ошибка отзыва привязок откатывает и её результат.
/// </para>
/// </remarks>
public sealed class FakeQuickSignInDeviceRepository
    : IQuickSignInDeviceRepository, IFakeTransactionParticipant
{
    private readonly List<QuickSignInDevice> _devices = [];
    private List<QuickSignInDevice>? _snapshot;

    /// <summary>
    /// Строки «таблицы».
    /// </summary>
    public IReadOnlyList<QuickSignInDevice> Items => _devices;

    /// <summary>
    /// Сколько раз бралась advisory-блокировка пользователя.
    /// </summary>
    public int LockCalls { get; private set; }

    /// <summary>
    /// Сколько раз строки добавлялись.
    /// </summary>
    public int AddCalls { get; private set; }

    /// <summary>
    /// Сколько раз строки обновлялись.
    /// </summary>
    public int UpdateCalls { get; private set; }

    /// <summary>
    /// Сколько раз вызывался массовый отзыв.
    /// </summary>
    public int RevokeAllCalls { get; private set; }

    /// <summary>
    /// Был ли массовый отзыв вызван внутри транзакции.
    /// </summary>
    public bool RevokeAllInTransaction { get; private set; }

    /// <summary>
    /// Подмена поведения массового отзыва — для проверки отката транзакции смены пароля.
    /// </summary>
    public Func<Guid, DateTimeOffset, UnitResult<Failure>>? RevokeAllBehavior { get; set; }

    /// <summary>
    /// Проверка «мы внутри транзакции»; тест подключает сюда <see cref="FakeUnitOfWork"/>.
    /// </summary>
    public Func<bool>? IsInTransaction { get; set; }

    /// <summary>
    /// Кладёт строку в «таблицу» без вызова <see cref="AddAsync"/>.
    /// </summary>
    public void Seed(QuickSignInDevice device) => _devices.Add(device);

    public Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success<QuickSignInDevice?, Failure>(Find(deviceId)));

    public Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdForUpdateAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success<QuickSignInDevice?, Failure>(Find(deviceId)));

    public Task<Result<int, Failure>> CountActiveByUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success<int, Failure>(
            _devices.Count(device => device.UserId == userId && !device.IsRevoked)));

    public Task<UnitResult<Failure>> AddAsync(
        QuickSignInDevice device,
        CancellationToken cancellationToken = default)
    {
        AddCalls++;

        var existing = Find(device.DeviceId);
        if (existing is not null)
        {
            // Глобальная уникальность device_id — так же, как ux_quick_sign_in_devices_device_id.
            return Task.FromResult(UnitResult.Failure(new Failure(Error.Conflict(
                ApiErrorCodes.QuickSignIn.DeviceTaken,
                "The device is already registered to another account."))));
        }

        _devices.Add(device);

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> UpdateAsync(
        QuickSignInDevice device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        UpdateCalls++;

        var index = _devices.FindIndex(candidate => candidate.Id == device.Id);
        if (index < 0)
        {
            _devices.Add(device);
        }
        else
        {
            _devices[index] = device;
        }

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> RevokeAllForUserAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RevokeAllCalls++;
        RevokeAllInTransaction |= IsInTransaction?.Invoke() ?? false;

        if (RevokeAllBehavior is { } behavior)
        {
            return Task.FromResult(behavior(userId, now));
        }

        foreach (var device in _devices.Where(candidate => candidate.UserId == userId && !candidate.IsRevoked))
        {
            device.Revoke(now);
        }

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> AcquireUserLockAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        LockCalls++;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public void BeginTransaction()
        => _snapshot = _devices.Select(Clone).ToList();

    public void CommitTransaction() => _snapshot = null;

    public void RollbackTransaction()
    {
        if (_snapshot is null)
        {
            return;
        }

        _devices.Clear();
        _devices.AddRange(_snapshot);
        _snapshot = null;
    }

    /// <summary>
    /// Строка «таблицы» по идентификатору устройства; отдаётся копия, как и у остальных чтений.
    /// </summary>
    public QuickSignInDevice? Find(Guid deviceId)
    {
        var stored = _devices.FirstOrDefault(candidate => candidate.DeviceId == deviceId);

        return stored is null ? null : Clone(stored);
    }

    /// <summary>
    /// Копия строки с тем же <c>Id</c>: обработчик мутирует копию, «таблица» ждёт записи.
    /// </summary>
    private static QuickSignInDevice Clone(QuickSignInDevice device)
    {
        var memberwiseClone = typeof(object).GetMethod(
            "MemberwiseClone",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        return (QuickSignInDevice)memberwiseClone.Invoke(device, null)!;
    }
}
