using BarberSearch.Application.Abstractions;
using BarberSearch.Application.EmailVerifications.RequestEmailVerification;
using BarberSearch.Application.Emails;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.EmailVerifications.RequestEmailVerificationByEmail;

/// <summary>
/// Переотправляет письмо подтверждения email по адресу из анонимного запроса.
/// </summary>
/// <remarks>
/// <para>
/// Это зеркало
/// <see cref="BarberSearch.Application.PasswordResets.RequestPasswordReset.RequestPasswordResetHandler"/>
/// для подтверждения адреса: пользователь, у которого истёк трёхдневный срок, уже не может
/// войти и воспользоваться авторизованной переотправкой, а токен из письма живёт 24 часа.
/// </para>
/// <para>
/// Анти-энумерация важнее честности ошибок: несуществующий, неактивный, уже подтверждённый,
/// пустой и кривой адрес, а также кулдаун 60 секунд дают одинаковый успех (<c>204</c>) без
/// письма. Единственный отказ — глобальный <c>409 auth.emailVerification.unavailable</c>,
/// когда почта или <c>App:PublicUrl</c> не настроены; он возвращается **до** поиска
/// пользователя, чтобы не стать оракулом существования адреса.
/// </para>
/// <para>
/// Выпуск токена и письма не дублируется: после предварительных проверок обработчик
/// делегирует в <see cref="RequestEmailVerificationHandler"/> по идентификатору найденного
/// пользователя. Шаблон письма, срок 24 часа, отзыв прежнего токена и строка outbox в одной
/// транзакции остаются в одном месте. Проигранная гонка переотправок (кулдаун из транзакции)
/// превращается в тихий успех: параллельный запрос уже поставил письмо в очередь.
/// </para>
/// <para>
/// Срок <see cref="User.EmailVerificationDeadline"/> не читается и не меняется: обработчик
/// обязан работать для аккаунта, у которого срок уже истёк, и не продлевает трёхдневное
/// окно — оно снимается только подтверждением адреса.
/// </para>
/// <para>
/// В лог попадают только идентификатор пользователя и коды ошибок: адрес получателя,
/// открытый токен и тело письма — персональные данные и секрет.
/// </para>
/// </remarks>
public sealed class RequestEmailVerificationByEmailHandler
    : ICommandHandler<RequestEmailVerificationByEmailCommand>
{
    private const string UNAVAILABLE_MESSAGE =
        "Email verification is not configured on this server.";

    private readonly IUserRepository _users;
    private readonly IEmailVerificationTokenRepository _tokens;
    private readonly IEmailSenderAvailability _emailAvailability;
    private readonly AppOptions _appOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ICommandHandler<RequestEmailVerificationCommand> _issuer;
    private readonly ILogger<RequestEmailVerificationByEmailHandler> _logger;

    public RequestEmailVerificationByEmailHandler(
        IUserRepository users,
        IEmailVerificationTokenRepository tokens,
        IEmailSenderAvailability emailAvailability,
        AppOptions appOptions,
        TimeProvider timeProvider,
        ICommandHandler<RequestEmailVerificationCommand> issuer,
        ILogger<RequestEmailVerificationByEmailHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(emailAvailability);
        ArgumentNullException.ThrowIfNull(appOptions);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(logger);

        _users = users;
        _tokens = tokens;
        _emailAvailability = emailAvailability;
        _appOptions = appOptions;
        _timeProvider = timeProvider;
        _issuer = issuer;
        _logger = logger;
    }

    /// <summary>
    /// Проверяет адрес и состояние пользователя, затем выпускает новый токен и письмо.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        RequestEmailVerificationByEmailCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var publicUrl = _appOptions.PublicUrl?.TrimEnd('/');

        // Глобальное состояние сервера проверяется до поиска пользователя: иначе 409
        // получали бы только существующие адреса и стал бы оракулом существования.
        if (!_emailAvailability.IsAvailable || string.IsNullOrWhiteSpace(publicUrl))
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.Auth.EmailVerificationUnavailable,
                UNAVAILABLE_MESSAGE));
        }

        var email = User.NormalizeEmail(command.Email);

        // Пустой и слишком длинный адрес отсекаются до репозитория и хеширования:
        // ответ всё равно Ok, но запрос в базу и письмо не нужны.
        if (email.Length == 0 || email.Length > Constants.MAX_EMAIL_LENGTH)
        {
            return UnitResult.Success<Failure>();
        }

        var userResult = await _users.GetByEmailAsync(email, cancellationToken);
        if (userResult.IsFailure)
        {
            // «Нет пользователя» и «адрес не прошёл проверку» неотличимы от успеха.
            // Любую другую ошибку репозитория не маскируем: это 500, а не тихий Ok.
            return IsUserLookupMiss(userResult.Error)
                ? UnitResult.Success<Failure>()
                : userResult.Error;
        }

        var user = userResult.Value;

        // Неактивный и уже подтверждённый аккаунт письма не получают: ответ такой же,
        // как для несуществующего адреса.
        if (!user.IsActive || user.IsEmailVerified)
        {
            return UnitResult.Success<Failure>();
        }

        var now = _timeProvider.GetUtcNow();

        var activeResult = await _tokens.GetActiveByUserIdAsync(user.Id, cancellationToken);
        if (activeResult.IsFailure)
        {
            return activeResult.Error;
        }

        // Кулдаун считается по IssuedAt — бизнес-времени выдачи, а не по CreatedAt строки.
        // Здесь он тихий: 409 раскрыл бы существование аккаунта. Сравнение строгое.
        if (activeResult.Value is { } activeToken &&
            activeToken.IssuedAt > now - EmailVerificationLifetime.RESEND_COOLDOWN)
        {
            return UnitResult.Success<Failure>();
        }

        // Выпуск делегируется существующему обработчику: он ещё раз читает пользователя,
        // проверяет подтверждение, конфигурацию почты и кулдаун, а затем одной транзакцией
        // отзывает прежний токен, вставляет новый и кладёт письмо в outbox.
        var issued = await _issuer.Handle(
            new RequestEmailVerificationCommand(user.Id),
            cancellationToken);

        if (issued.IsFailure)
        {
            // Проигранная гонка двух переотправок — не ошибка клиента и не 500:
            // параллельный запрос уже выпустил письмо, для клиента это тихий успех.
            if (IsCooldownRace(issued.Error))
            {
                _logger.LogInformation(
                    "Concurrent email verification request for user {UserId} won the race.",
                    user.Id);

                return UnitResult.Success<Failure>();
            }

            return issued.Error;
        }

        // Успешную постановку письма в outbox уже залогировал RequestEmailVerificationHandler:
        // в лог попадает только идентификатор пользователя, без адреса и токена.
        return UnitResult.Success<Failure>();
    }

    private static bool IsUserLookupMiss(Failure failure)
        => failure.Errors.All(error =>
            error.Code is ApiErrorCodes.User.NotFound or ApiErrorCodes.User.EmailInvalid);

    private static bool IsCooldownRace(Failure failure)
        => failure.Errors.Any(error =>
            error.Code == ApiErrorCodes.Auth.EmailVerificationCooldown ||
            error.Code.EndsWith(".concurrencyConflict", StringComparison.Ordinal));
}
