using System.Reflection;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IClientTelegramSettingsRepository"/>: одна строка на пользователя,
/// как первичный ключ <c>user_id</c> в PostgreSQL.
/// </summary>
/// <remarks>
/// Поиск по хешу повторяет правило настоящего репозитория: срок кода сравнивается с
/// переданным «сейчас», поэтому просроченный код фейк не возвращает. Участник фейковой
/// транзакции восстанавливает строки при откате: обработчик привязки мутирует найденный
/// агрегат до сохранения, и тест «сбой сохранения» должен видеть прежнее состояние.
/// </remarks>
public sealed class FakeClientTelegramSettingsRepository
    : IClientTelegramSettingsRepository, IFakeTransactionParticipant
{
    private readonly Dictionary<Guid, ClientTelegramSettings> _settings = [];
    private Dictionary<Guid, ClientTelegramSettings>? _snapshot;

    public IReadOnlyCollection<ClientTelegramSettings> All => _settings.Values;

    public int AddCalls { get; private set; }

    public int UpdateCalls { get; private set; }

    public int FindByLinkCodeCalls { get; private set; }

    /// <summary>Подмена ошибки чтения настроек пользователя.</summary>
    public Failure? FindFailure { get; set; }

    /// <summary>Подмена ошибки поиска по хешу кода привязки.</summary>
    public Failure? FindByLinkCodeFailure { get; set; }

    /// <summary>Подмена ошибки вставки настроек.</summary>
    public Failure? AddFailure { get; set; }

    /// <summary>
    /// Хук перед вставкой: тест может «посадить» строку победителя гонки, чтобы
    /// <see cref="AddAsync"/> вернул unique violation, как параллельная транзакция.
    /// </summary>
    public Action? OnAdd { get; set; }

    /// <summary>Подмена ошибки сохранения настроек.</summary>
    public Failure? UpdateFailure { get; set; }

    public void Seed(ClientTelegramSettings settings)
        => _settings[settings.UserId] = settings;

    public Task<Result<ClientTelegramSettings?, Failure>> FindByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (FindFailure is { } failure)
        {
            return Task.FromResult(Result.Failure<ClientTelegramSettings?, Failure>(failure));
        }

        _settings.TryGetValue(userId, out var settings);

        return Task.FromResult(
            Result.Success<ClientTelegramSettings?, Failure>(settings));
    }

    public Task<Result<ClientTelegramSettings?, Failure>> FindByTelegramLinkCodeHashAsync(
        string codeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        FindByLinkCodeCalls++;

        if (FindByLinkCodeFailure is { } failure)
        {
            return Task.FromResult(Result.Failure<ClientTelegramSettings?, Failure>(failure));
        }

        var settings = _settings.Values.FirstOrDefault(candidate =>
            candidate.TelegramLinkCodeHash == codeHash
            && candidate.TelegramLinkCodeExpiresAt > now);

        return Task.FromResult(
            Result.Success<ClientTelegramSettings?, Failure>(settings));
    }

    public Task<UnitResult<Failure>> AddAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default)
    {
        AddCalls++;

        if (AddFailure is { } failure)
        {
            return Task.FromResult(UnitResult.Failure(failure));
        }

        OnAdd?.Invoke();

        if (_settings.ContainsKey(settings.UserId))
        {
            return Task.FromResult(UnitResult.Failure(new Failure(Error.Conflict(
                ApiErrorCodes.ClientTelegramSettings.AddUniqueViolation,
                "Client Telegram settings for this user already exist."))));
        }

        _settings[settings.UserId] = settings;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public Task<UnitResult<Failure>> UpdateAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default)
    {
        UpdateCalls++;

        if (UpdateFailure is { } failure)
        {
            return Task.FromResult(UnitResult.Failure(failure));
        }

        _settings[settings.UserId] = settings;

        return Task.FromResult(UnitResult.Success<Failure>());
    }

    public void BeginTransaction()
        => _snapshot = _settings.ToDictionary(
            entry => entry.Key,
            entry => Clone(entry.Value));

    public void CommitTransaction() => _snapshot = null;

    public void RollbackTransaction()
    {
        if (_snapshot is null)
        {
            return;
        }

        _settings.Clear();

        foreach (var entry in _snapshot)
        {
            _settings[entry.Key] = entry.Value;
        }

        _snapshot = null;
    }

    private static ClientTelegramSettings Clone(ClientTelegramSettings settings)
    {
        var memberwiseClone = typeof(object).GetMethod(
            "MemberwiseClone",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        return (ClientTelegramSettings)memberwiseClone.Invoke(settings, null)!;
    }
}
