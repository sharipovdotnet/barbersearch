using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Bookings.BookingChangeEmail;
using BarberSearch.Application.Push.BarberBooking;
using BarberSearch.Application.Push.BarberRequest;
using BarberSearch.Application.Push.BookingCreated;
using BarberSearch.Application.Push.BookingStatus;
using BarberSearch.Application.Reviews;
using BarberSearch.Application.SupportRequests;
using BarberSearch.Application.SupportRequests.Admin;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Application.Users.Passwords;
using Microsoft.Extensions.DependencyInjection;

namespace BarberSearch.Application;

/// <summary>
/// Регистрация обработчиков слоя Application.
/// </summary>
/// <remarks>
/// Сборка сканируется, а не перечисляется вручную: новый обработчик достаточно добавить классом,
/// реализующим <c>ICommandHandler&lt;TCommand&gt;</c>, <c>ICommandHandler&lt;TResponse, TCommand&gt;</c>
/// или <c>IQueryHandler&lt;TResponse, TQuery&gt;</c>. Время жизни — scoped: обработчик работает через
/// репозитории, а они живут в рамках одного запроса.
/// </remarks>
public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует все обработчики команд и запросов сборки <c>BarberSearch.Application</c>.
    /// </summary>
    /// <param name="services">Коллекция сервисов приложения.</param>
    /// <returns>Та же коллекция сервисов — для цепочки вызовов.</returns>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // Политика паролей не хранит состояния: словарь загружается лениво один раз,
        // поэтому один экземпляр на приложение.
        services.AddSingleton<IPasswordPolicy, PasswordPolicy>();

        // Пересчёт рейтинга — application-сервис, а не обработчик: его вызывают три
        // команды отзыва (правка, публикация, скрытие), и каждая делает это внутри своей
        // транзакции. С R-35 создание отзыв не пересчитывает: отзыв создаётся скрытым.
        services.AddScoped<ReviewRatingRecalculator>();

        // Событие создания брони — application-сервис, а не обработчик: его вызывает
        // CreateBookingHandler внутри транзакции записи, и он не является командой тика.
        // Scoped, потому что пишет через ApplicationDbContext запроса.
        services.AddScoped<IBookingCreatedPushNotifier, BookingCreatedPushNotifier>();

        // Событие статуса — тот же слой и то же время жизни: его вызывают обработчики
        // подтверждения, отмены и переноса после сохранения брони. Отдельный класс, а не
        // вторая регистрация BookingCreatedPushNotifier: у них разные контракты, и общий
        // у них только BookingPushEnqueuer.
        services.AddScoped<IBookingStatusPushNotifier, BookingStatusPushNotifier>();

        // События мастеру — вторая сторона тех же записей: клиент записался или запись
        // отменили. Отдельный сервис, потому что получатель другой (владелец профиля),
        // а у гостевой брони клиента-пользователя нет.
        services.AddScoped<IBarberBookingPushNotifier, BarberBookingPushNotifier>();

        // Решение по заявке на мастера — третий предмет push-очереди, а не событие брони.
        // Скан ниже регистрирует только обработчики, поэтому уведомитель объявлен явно:
        // его вызывают ApproveBarberRequestHandler и RejectBarberRequestHandler внутри
        // транзакции решения.
        services.AddScoped<IBarberRequestPushNotifier, BarberRequestPushNotifier>();

        // Письмо об отмене/переносе из приложения — scoped: пишет через ApplicationDbContext
        // запроса и читает снимок каталога тем же scope. Push и письмо — два канала одного
        // решения «молчим или информируем», поэтому у них одинаковое время жизни.
        services.AddScoped<IBookingChangeEmailNotifier, BookingChangeEmailNotifier>();

        // Telegram-пинг операторам поддержки — application-сервис, а не обработчик: его
        // вызывают создание обращения и отправка сообщения клиентом после успешного коммита.
        services.AddScoped<ISupportTelegramNotifier, SupportTelegramNotifier>();

        // Общая постановка Telegram-событий о брони: клиентские и мастерские виды, гейты
        // канала, чата и поверхности. Scoped — читает настройки и пишет очередь в scope запроса.
        services.AddScoped<TelegramNotificationEnqueuer>();

        // События брони в Telegram — один порт на создание, подтверждение, отмену и перенос:
        // обработчики вызывают его после сохранения брони через BookingTelegramNotify.
        services.AddScoped<IBookingTelegramNotifier, BookingTelegramNotifier>();

        // Сборка админской карточки обращения: чтение клиента, авторов и последних броней.
        // Scoped: работает через scoped-репозитории того же запроса.
        services.AddScoped<AdminSupportRequestDetailBuilder>();

        services.Scan(scan => scan.FromAssemblies([assembly])
            .AddClasses(classes => classes
                .AssignableToAny(
                    typeof(ICommandHandler<,>),
                    typeof(ICommandHandler<>),
                    typeof(IQueryHandler<,>)))
            .AsSelfWithInterfaces()
            .WithScopedLifetime());

        return services;
    }
}
