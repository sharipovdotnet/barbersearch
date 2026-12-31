using BarberSearch.Application.BarberProfiles;
using BarberSearch.Application.BarberProfiles.Admin;
using BarberSearch.Application.BarberProfiles.GetBarberSlots;
using BarberSearch.Application.BarberProfiles.SearchBarbers;
using BarberSearch.Application.Common;
using BarberSearch.Application.Photos.Admin;
using BarberSearch.Application.PortfolioPhotos;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.BarberProfiles.Admin;
using BarberSearch.Contracts.BarberProfiles.FindBarberProfileSalon;
using BarberSearch.Contracts.BarberProfiles.GetBarberBookingOptions;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Contracts.BarberProfiles.SearchBarbers;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.BarberSalons;
using BarberSearch.Domain.BarberServices;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.PortfolioPhotos;
using BarberSearch.Domain.Salons;
using BarberSearch.Infrastructure.Postgresql.Audit;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shared;

namespace BarberSearch.Infrastructure.Postgresql.Repositories;

/// <summary>
/// Репозиторий агрегата <see cref="BarberProfile"/>.
/// </summary>
public sealed class BarberProfileRepository : RepositoryBase<BarberProfile>, IBarberProfileRepository
{
    /// <summary>
    /// Сколько значений отдаёт подсказка фильтра «дополнительные услуги».
    /// </summary>
    private const int ADDITIONAL_SERVICE_SUGGESTION_LIMIT = 100;

    private readonly ILogger<BarberProfileRepository> _logger;
    private readonly TimeProvider _timeProvider;

    public BarberProfileRepository(
        ApplicationDbContext context,
        AuditTrail? auditTrail = null,
        ILogger<BarberProfileRepository>? logger = null,
        TimeProvider? timeProvider = null)
        : base(context, auditTrail)
    {
        // Необязательный журнал: юнит-тесты собирают репозиторий без DI, а поиску нужен только
        // LogDebug о пропущенном профиле с неразрешимым поясом.
        _logger = logger ?? NullLogger<BarberProfileRepository>.Instance;

        // Часы тоже необязательны: unit-тесты трансляции SQL собирают репозиторий без DI,
        // а фильтру доступности нужен только «сейчас» для проверки «визит в будущем».
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<Result<BarberProfile, Failure>> GetRootByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(Context.BarberProfiles, id, cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithSalonsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles.Include(x => x.Salons),
            id,
            cancellationToken);

    public async Task<Result<BarberProfile?, Failure>> GetWithSalonsByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Уникальный индекс ux_barber_profiles_user_id гарантирует не больше одной строки.
        // Отслеживание включено: вызывающий добавляет привязку и сохраняет профиль через
        // UpdateAsync; xmin приходит вместе с прочитанной строкой. null — профиля ещё нет,
        // это штатное состояние барбера, не завершившего онбординг, а не ошибка.
        var profile = await Context.BarberProfiles
            .Include(x => x.Salons)
            .FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);

        return profile;
    }

    public async Task<Result<BarberProfile?, Failure>> FindByTelegramVerificationCodeHashAsync(
        string codeHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(codeHash))
        {
            return (BarberProfile?)null;
        }

        // Отслеживание включено: вызывающий подтвердит имя доменным методом и сохранит
        // агрегат через UpdateAsync. Срок ожидания в SQL не проверяется — истёкший код
        // разбирает домен, чтобы поиск не принимал решение за него.
        var profile = await Context.BarberProfiles
            .FirstOrDefaultAsync(
                candidate => candidate.TelegramVerificationCodeHash == codeHash,
                cancellationToken);

        return profile;
    }

    public Task<Result<BarberProfile, Failure>> GetWithSalonsAndSchedulesAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles
                .Include(x => x.Salons)
                    .ThenInclude(salon => salon.WorkingSchedules),
            id,
            cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithServicesAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles.Include(x => x.Services),
            id,
            cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithPhotosAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles.Include(x => x.PortfolioPhotos),
            id,
            cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithSpecializationsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles.Include(x => x.BarberSpecializations),
            id,
            cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithTimeOffsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles.Include(x => x.TimeOffs),
            id,
            cancellationToken);

    public Task<Result<BarberProfile, Failure>> GetWithScheduleAsync(
        Guid id,
        CancellationToken cancellationToken = default)
        => GetProfileAsync(
            Context.BarberProfiles
                .Include(x => x.Salons)
                    .ThenInclude(salon => salon.WorkingSchedules)
                .Include(x => x.Salons)
                    .ThenInclude(salon => salon.ScheduleExceptions)
                .Include(x => x.TimeOffs)
                .AsSplitQuery(),
            id,
            cancellationToken);

    public async Task<Result<Guid, Failure>> GetOwnerIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var ownerId = await Context.BarberProfiles
            .AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => (Guid?)x.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (ownerId is null)
        {
            return NotFound(ApiErrorCodes.BarberProfile.NotFound, nameof(BarberProfile), id);
        }

        return ownerId.Value;
    }

    /// <summary>
    /// Фотография портфолио по паре (профиль, URL) — данные для раздачи файла.
    /// </summary>
    /// <remarks>
    /// Один join фотографии с профилем, без загрузки агрегата и других коллекций.
    /// Фильтра по флагам здесь нет намеренно: видимость решает вызывающий код, а владельцу
    /// и администратору скрытый кадр тоже нужен (иначе превью в кабинете были бы битыми).
    /// Индекс не добавляется: строк на профиль максимум десять, и запрос идёт по
    /// <c>ix_portfolio_photos_barber_profile_id_sort_order</c>.
    /// </remarks>
    public async Task<PortfolioPhotoAccess?> GetPortfolioPhotoAccessAsync(
        Guid barberProfileId,
        string url,
        CancellationToken cancellationToken = default)
    {
        return await (from photo in Context.PortfolioPhotos.AsNoTracking()
                      join profile in Context.BarberProfiles.AsNoTracking()
                          on photo.BarberProfileId equals profile.Id
                      where photo.BarberProfileId == barberProfileId
                            && photo.Url == url
                      select new PortfolioPhotoAccess(
                          profile.UserId,
                          photo.IsPublished,
                          photo.IsBlocked,
                          photo.ModerationStatus))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Result<BarberSalon, Failure>> GetSalonAsync(
        Guid barberProfileId,
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        // Узкое чтение одного салона вместе с расписанием: профиль, его услуги, фото,
        // специализации и отпуска для FindBarberProfileSalon не нужны.
        var salon = await Context.BarberSalons
            .AsNoTracking()
            .Include(x => x.WorkingSchedules)
            .FirstOrDefaultAsync(
                x => x.BarberProfileId == barberProfileId && x.SalonId == salonId,
                cancellationToken);

        if (salon is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.BarberProfile.FindSalonNotFound,
                DomainMessages.BARBER_NOT_IN_SALON,
                salonId));
        }

        return salon;
    }

    public async Task<Result<IReadOnlyList<BarberSalonSummaryResponse>, Failure>> GetSalonSummariesAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        // Привязки не фильтруются по is_active и модерации: «Мои салоны» — список работы
        // барбера, а не витрина. Владелец должен видеть салон на проверке или отклонённый
        // вместе с причиной отказа — иначе он не поймёт, почему салона нет в поиске.
        var rows = await (
                from link in Context.BarberSalons.AsNoTracking()
                join salon in Context.Salons.AsNoTracking() on link.SalonId equals salon.Id
                where link.BarberProfileId == barberProfileId
                orderby link.IsPrimary descending, salon.Name, salon.Id
                select new BarberSalonSummaryResponse(
                    salon.Id,
                    salon.Name,
                    salon.City,
                    salon.Address,
                    salon.TimeZoneId,
                    link.IsPrimary,
                    salon.Country,
                    salon.PostalCode,
                    salon.Latitude,
                    salon.Longitude,
                    salon.PhoneNumber == null ? null : (string)salon.PhoneNumber,
                    salon.WebsiteUrl,
                    salon.OwnerUserId,
                    salon.ModerationStatus,
                    salon.RejectionReason,
                    salon.Kind,
                    salon.IsListed))
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return rows;
        }

        // Часы салона читаются вторым запросом сразу на все салоны профиля: их один-два,
        // поэтому N+1 нет, а группировка в SQL дала бы хрупкую трансляцию. В контракт
        // уходит семь дней Monday..Sunday; всё, что не полная неделя, — `null` («не задано»).
        var salonIds = rows.Select(row => row.SalonId).Distinct().ToArray();

        var hoursRows = await Context.SalonWorkingHours
            .AsNoTracking()
            .Where(hours => salonIds.Contains(hours.SalonId))
            .Select(hours => new
            {
                hours.SalonId,
                hours.DayOfWeek,
                hours.IsDayOff,
                hours.StartTime,
                hours.EndTime
            })
            .ToListAsync(cancellationToken);

        var hoursBySalon = new Dictionary<Guid, SalonHoursRow[]>(salonIds.Length);

        foreach (var group in hoursRows.GroupBy(hours => hours.SalonId))
        {
            var salonHours = group
                .Select(hours => new SalonHoursRow(
                    hours.DayOfWeek,
                    hours.IsDayOff,
                    hours.StartTime,
                    hours.EndTime))
                .ToArray();

            // Решение #1: набор не из нуля и не из семи строк — повреждённые данные,
            // читаются как «не задано», но молчать о них нельзя.
            if (salonHours.Length is not 0 and not Constants.DAYS_IN_WEEK)
            {
                LogCorruptedSalonHours(group.Key, salonHours.Length);
            }

            hoursBySalon[group.Key] = salonHours;
        }

        rows = rows
            .Select(row => row with
            {
                WorkingHours = hoursBySalon.TryGetValue(row.SalonId, out var salonHours)
                    ? SalonHoursFrame.ToScheduleDays(salonHours)
                    : null
            })
            .ToList();

        return rows;
    }

    public async Task<Result<IReadOnlyList<SalonBarberResponse>, Failure>> GetSalonBarbersAsync(
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        // Привязки не фильтруются по активности профиля или модерации салона:
        // владелец управляет составом и до публикации, а выключенный мастер должен
        // быть виден в списке, иначе его нельзя убрать.
        var rows = await (
                from link in Context.BarberSalons.AsNoTracking()
                join profile in Context.BarberProfiles.AsNoTracking()
                    on link.BarberProfileId equals profile.Id
                join user in Context.Users.AsNoTracking()
                    on profile.UserId equals user.Id
                where link.SalonId == salonId
                orderby profile.DisplayName.Value, profile.Id
                select new SalonBarberResponse(
                    profile.Id,
                    profile.UserId,
                    profile.DisplayName.Value,
                    (string)user.Email,
                    profile.IsActive,
                    profile.IsVerified))
            .ToListAsync(cancellationToken);

        return rows;
    }

    public async Task<Result<IReadOnlyList<SalonBarberResponse>, Failure>>
        SearchSalonBarberCandidatesAsync(
            Guid salonId,
            string search,
            int limit,
            CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Result.Success<IReadOnlyList<SalonBarberResponse>, Failure>([]);
        }

        var pattern = BuildSearchPattern(search);

        // NOT EXISTS по связи, а не LEFT JOIN: привязка не размножает строку профиля,
        // а unique-индекс (barber_profile_id, salon_id) делает проверку дешёвой.
        var rows = await (
                from profile in Context.BarberProfiles.AsNoTracking()
                join user in Context.Users.AsNoTracking()
                    on profile.UserId equals user.Id
                where profile.IsActive
                      && !Context.BarberSalons.Any(link =>
                          link.SalonId == salonId && link.BarberProfileId == profile.Id)
                      && (EF.Functions.ILike(profile.DisplayName.Value, pattern, "\\")
                          || EF.Functions.ILike((string)user.Email, pattern, "\\"))
                orderby profile.DisplayName.Value, profile.Id
                select new SalonBarberResponse(
                    profile.Id,
                    profile.UserId,
                    profile.DisplayName.Value,
                    (string)user.Email,
                    profile.IsActive,
                    profile.IsVerified))
            .Take(limit)
            .ToListAsync(cancellationToken);

        return rows;
    }

    public async Task<Result<BarberProfile, Failure>> GetForRatingUpdateAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        // Узкое чтение корня: пять коллекций для UpdateRating не нужны, а row lock
        // сериализует конкурентные пересчёты одного профиля (AGENT.md §12.2).
        // Сырой SQL намеренно не композируется с LINQ: FOR UPDATE должен остаться
        // в том же запросе, что и чтение строки.
        //
        // xmin указывается явно: PostgreSQL не включает системные колонки в SELECT *,
        // а EF Core ждёт xmin в проекции — иначе токен конкурентности (R-05) не
        // материализуется, и UPDATE уходит с xmin = 0.
        var profiles = await Context.BarberProfiles
            .FromSqlInterpolated($"SELECT *, xmin FROM barber_profiles WHERE id = {id} FOR UPDATE")
            .ToListAsync(cancellationToken);

        var profile = profiles.SingleOrDefault();

        if (profile is null)
        {
            return NotFound(ApiErrorCodes.BarberProfile.NotFound, nameof(BarberProfile), id);
        }

        return profile;
    }

    public async Task<Result<IReadOnlyList<BarberProfile>, Failure>> GetByIdsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var idList = ids.Distinct().ToArray();

        if (idList.Length == 0)
        {
            return Array.Empty<BarberProfile>();
        }

        // Только корни, без дочерних коллекций: это путь поиска и расчёта слотов,
        // где Include пяти коллекций дал бы декартов взрыв (AGENT.md §15.6).
        var profiles = await Context.BarberProfiles
            .AsNoTracking()
            .Where(x => idList.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return profiles;
    }

    /// <summary>
    /// Страница профилей: сначала с рейтингом, затем «без отзывов». Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Глубина offset-выдачи ограничена: <c>page * pageSize</c> не может превышать
    /// <see cref="MAX_PAGE_OFFSET"/> (10 000), иначе <c>400</c> с кодом
    /// <c>barberProfile.paging.depth</c> — до обращения к базе.
    /// </remarks>
    public async Task<Result<IReadOnlyList<BarberProfile>, Failure>> GetPagedAsync(
        int page,
        int pageSize,
        bool onlyActive = true,
        CancellationToken cancellationToken = default)
    {
        if (ValidatePaging(
                page,
                pageSize,
                ApiErrorCodes.BarberProfile.PagingPageInvalid,
                ApiErrorCodes.BarberProfile.PagingPageSizeInvalid) is { } pagingError)
        {
            return pagingError;
        }

        if (ValidatePageOffset(
                page,
                pageSize,
                ApiErrorCodes.BarberProfile.PagingDepthInvalid) is { } depthError)
        {
            return depthError;
        }

        var query = Context.BarberProfiles.AsNoTracking();

        if (onlyActive)
        {
            query = query.Where(x => x.IsActive);
        }

        var profiles = await query
            // В PostgreSQL ORDER BY ... DESC ставит NULL первыми, поэтому «профили без отзывов»
            // отодвигаются явным ключом (rating IS NULL): сначала с рейтингом, потом остальные.
            .OrderBy(x => x.Rating == null)
            .ThenByDescending(x => x.Rating)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return profiles;
    }

    public async Task<Result<BarberService, Failure>> GetServiceAsync(
        Guid barberProfileId,
        Guid barberServiceId,
        CancellationToken cancellationToken = default)
    {
        // Узкое чтение строки barber_services: весь агрегат с пятью коллекциями
        // для проверки цены и активности не нужен (AGENT.md §15.6).
        var service = await Context.BarberServices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == barberServiceId && x.BarberProfileId == barberProfileId,
                cancellationToken);

        if (service is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.BarberProfile.ServiceNotFound,
                $"""
                 Barber profile '{barberProfileId}' does not provide service
                 '{barberServiceId}'.
                 """,
                barberServiceId));
        }

        return service;
    }

    public async Task<Result<bool, Failure>> ExistsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var exists = await Context.BarberProfiles
            .AsNoTracking()
            .AnyAsync(x => x.Id == id, cancellationToken);

        return exists;
    }

    public async Task<Result<bool, Failure>> HasSalonAsync(
        Guid barberProfileId,
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        var worksAtSalon = await Context.BarberSalons
            .AsNoTracking()
            .AnyAsync(
                link => link.BarberProfileId == barberProfileId && link.SalonId == salonId,
                cancellationToken);

        return worksAtSalon;
    }

    public async Task<Result<IReadOnlyList<BarberSearchItemResponse>, Failure>> SearchAsync(
        BarberSearchFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (filter.Limit <= 0)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.Common.BarberSearchLimitInvalid,
                "Search limit must be positive.",
                nameof(filter.Limit)));
        }

        // Отпуск накрывает весь локальный день основного салона — профиль не показывается.
        // Список читается до фильтров и только при заданной дате: в C# нужен пояс салона,
        // а AT TIME ZONE по строке падает на исторических Windows-идентификаторах (D11).
        IReadOnlyList<Guid>? blockedProfileIds = null;

        if (filter.Date is { } searchDate)
        {
            var blockedResult = await GetDayBlockedProfileIdsAsync(searchDate, cancellationToken);
            if (blockedResult.IsFailure)
            {
                return blockedResult.Error;
            }

            blockedProfileIds = blockedResult.Value;
        }

        // Фильтр доступности — двухфазный. Сначала тот же публичный набор с остальными
        // фильтрами и правилом отпуска на весь день (предикат доступности ещё не добавлен),
        // затем один пакетный расчёт свободных окон и только потом финальный keyset-запрос
        // с предикатом по готовым идентификаторам. Порядок важен: фильтрация идёт до
        // OrderBy/Take, поэтому курсор и порядок остаются прежними, а не «добираются» после
        // страницы. Пустой набор доступных — пустая страница, а не «фильтр не задан».
        if (filter.Time is { } time)
        {
            if (filter.Date is not { } timeDate)
            {
                return new Failure(Error.Validation(
                    ApiErrorCodes.Common.BarberSearchTimeInvalid,
                    "The time filter requires a date.",
                    nameof(filter.Date)));
            }

            var candidateIds = await ApplySearchFilters(
                    Context.BarberProfiles.AsNoTracking(),
                    filter,
                    blockedProfileIds)
                .Select(profile => profile.Id)
                .ToListAsync(cancellationToken);

            var availableProfileIds = await GetAvailableProfileIdsAsync(
                candidateIds,
                timeDate,
                time,
                filter.HairServiceId,
                cancellationToken);

            if (availableProfileIds.Count == 0)
            {
                return new List<BarberSearchItemResponse>();
            }

            filter = filter with { AvailableProfileIds = availableProfileIds };
        }

        // Только публичная выдача, фильтры, курсор, проекция и порядок — в
        // BuildSearchRowsQuery: unit-тест проверяет их трансляцию через ToQueryString без базы
        // (см. AdditionalServiceSearchQueryTests и GeoSearchQueryTests).
        var rows = await BuildSearchRowsQuery(
                Context.BarberProfiles.AsNoTracking(),
                filter,
                blockedProfileIds)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return new List<BarberSearchItemResponse>();
        }

        var profileIds = rows.Select(row => row.Id).ToArray();
        var userIds = rows.Select(row => row.UserId).ToArray();

        // Название и город основного салона — второй запрос на уже урезанный набор id.
        // Так основной запрос остаётся простым EXISTS-запросом без JOIN коллекций.
        // Публичность салона — общий предикат SalonVisibility, чтобы избранное не завело
        // собственную чуть другую версию.
        var salons = await (
            from link in Context.BarberSalons.AsNoTracking()
            join salon in SalonVisibility.WherePublic(Context.Salons.AsNoTracking())
                on link.SalonId equals salon.Id
            where profileIds.Contains(link.BarberProfileId)
            orderby link.IsPrimary descending, link.Id
            select new
            {
                link.BarberProfileId,
                link.SalonId,
                salon.Name,
                salon.City,
                salon.Kind
            }).ToListAsync(cancellationToken);

        var primarySalons = salons
            .GroupBy(salon => salon.BarberProfileId)
            .ToDictionary(group => group.Key, group => group.First());

        // Аватар — свойство владельца, а не профиля: тот же приём, что у салона, — второй
        // запрос по уже урезанному набору id. Основной keyset-запрос остаётся на индексе,
        // без join'а users; количество строк по-прежнему ровно Limit.
        var avatars = await BuildSearchAvatarsQuery(Context, userIds)
            .ToListAsync(cancellationToken);

        var avatarUrls = avatars.ToDictionary(user => user.UserId, user => user.AvatarUrl);

        return rows
            .Select(row =>
            {
                avatarUrls.TryGetValue(row.UserId, out var avatarUrl);

                // Аватар и поля салона применяются одним `with`: строка поиска обходится
                // один раз, а `ToList` в конце — единственный.
                var enriched = primarySalons.TryGetValue(row.Id, out var salon)
                    ? row with
                    {
                        AvatarUrl = avatarUrl,
                        PrimarySalonId = salon.SalonId,
                        PrimarySalonName = salon.Name,
                        City = salon.City,
                        PrimaryPlaceKind = salon.Kind
                    }
                    : row with { AvatarUrl = avatarUrl };

                return new BarberSearchItemResponse(
                    enriched.Id,
                    enriched.DisplayName,
                    enriched.Grade,
                    enriched.YearsOfExperience,
                    enriched.Languages,
                    enriched.Rating,
                    enriched.ReviewsCount,
                    enriched.IsVerified,
                    enriched.PrimarySalonId,
                    enriched.PrimarySalonName,
                    enriched.City,
                    enriched.PrimaryPlaceKind,
                    enriched.AdditionalServices,
                    enriched.AvatarUrl,
                    enriched.DistanceKm);
            })
            .ToList();
    }

    /// <summary>
    /// Строки keyset-выдачи поиска: фильтры, проекция, порядок и курсор в одном запросе.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вынесено из <see cref="SearchAsync"/>, чтобы unit-тест проверил трансляцию обоих
    /// порядков через <c>ToQueryString()</c> без базы: гео-режим обязан дать <c>ORDER BY</c>
    /// по расстоянию, обычный — прежний <c>rating DESC NULLS LAST, id</c>.
    /// </para>
    /// <para>
    /// Проекция в <see cref="BarberSearchRow"/> идёт <b>до</b> сортировки: в гео-режиме
    /// фильтр курсора и порядок считаются по уже спроецированному <c>DistanceKm</c>, а не
    /// по повторённой в трёх местах подзапросе-расстоянии.
    /// </para>
    /// </remarks>
    /// <param name="query">Исходный запрос профилей.</param>
    /// <param name="filter">Разобранные фильтры.</param>
    /// <param name="blockedProfileIds">
    /// Профили, накрытые отпуском на весь локальный день основного салона (D10).
    /// </param>
    internal IQueryable<BarberSearchRow> BuildSearchRowsQuery(
        IQueryable<BarberProfile> query,
        BarberSearchFilter filter,
        IReadOnlyCollection<Guid>? blockedProfileIds = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(filter);

        query = ApplySearchFilters(query, filter, blockedProfileIds);

        return filter.Location is { } location
            ? BuildDistanceSearchRowsQuery(query, filter, location)
            : BuildRatingSearchRowsQuery(query, filter);
    }

    /// <summary>
    /// Прежний порядок выдачи: <c>rating DESC NULLS LAST, id</c>.
    /// </summary>
    /// <remarks>
    /// PostgreSQL по умолчанию ставит NULL первыми при DESC, поэтому порядок задан тремя
    /// ключами: сначала «есть ли рейтинг», затем рейтинг, затем id. Этот порядок терм в терм
    /// совпадает с выражением индекса
    /// <c>ix_barber_profiles_search_keyset (((rating IS NULL)), rating DESC, id)</c>
    /// WHERE is_active AND is_verified, поэтому планировщик идёт по индексу и останавливается
    /// после Limit, не сортируя все видимые профили. Курсор этого режима применён выше,
    /// в <see cref="ApplySearchFilters"/>.
    /// </remarks>
    private static IQueryable<BarberSearchRow> BuildRatingSearchRowsQuery(
        IQueryable<BarberProfile> query,
        BarberSearchFilter filter)
        => query
            .OrderBy(profile => profile.Rating == null)
            .ThenByDescending(profile => profile.Rating)
            .ThenBy(profile => profile.Id)
            .Take(filter.Limit)
            .Select(profile => new BarberSearchRow(
                profile.Id,
                profile.UserId,
                profile.DisplayName.Value,
                profile.Grade,
                profile.YearsOfExperience.Value,
                profile.Languages.ToList(),
                profile.Rating,
                profile.ReviewsCount,
                profile.IsVerified,
                null,
                null,
                null,
                null,
                profile.AdditionalServices.ToList(),
                null,
                null));

    /// <summary>
    /// Гео-порядок выдачи: <c>distance IS NULL, distance ASC, id ASC</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ближайший салон — минимум расстояния по <b>активным</b> салонам барбера
    /// (<c>IsActive && ModerationStatus == Active</c>): те же условия видимости, что у фильтра
    /// города. Салон без активной записи не учитывается, поэтому у барбера только с закрытыми
    /// салонами <c>DistanceKm</c> = <c>null</c>, и он уходит в последнюю группу.
    /// </para>
    /// <para>
    /// Формула — локальная равнопромежуточная аппроксимация:
    /// <c>dLat = (Latitude − lat) · 111.32</c>,
    /// <c>dLon = (Longitude − lon) · 111.32 · cos(latRad)</c>,
    /// <c>distanceKm = √(dLat² + dLon²)</c>. Это не haversine: на городских расстояниях
    /// (единицы-десятки километров) кривизна Земли меняет результат на доли процента, а порядок
    /// «сначала ближайшие» от неё не зависит. Зато формула состоит из сложения, умножения и
    /// <c>sqrt</c>, которые PostgreSQL считает напрямую, — haversine потребовал бы
    /// тригонометрии в SQL на каждую строку. <c>cos(latRad)</c> считается в C# <b>один раз</b>:
    /// это константа запроса, а не выражение на строку.
    /// </para>
    /// <para>
    /// Рейтинг в гео-порядке не участвует: курсор остаётся двухключевым
    /// <c>(distance, id)</c> и стабильным, а «сначала ближайшие» не разбавляется рейтингом.
    /// Курсор этого режима применён здесь, а не в <see cref="ApplySearchFilters"/>, потому что
    /// фильтровать нужно по спроецированному расстоянию; null-группа продолжается по id.
    /// </para>
    /// </remarks>
    /// <param name="query">Запрос профилей с уже применёнными фильтрами и видимостью.</param>
    /// <param name="filter">Разобранные фильтры; <see cref="BarberSearchFilter.Location"/> задан.</param>
    /// <param name="location">Геопозиция клиента.</param>
    private IQueryable<BarberSearchRow> BuildDistanceSearchRowsQuery(
        IQueryable<BarberProfile> query,
        BarberSearchFilter filter,
        SearchLocation location)
    {
        var latitude = location.Latitude;
        var longitude = location.Longitude;

        // cos(latRad) — константа запроса: один Math.Cos в C#, а не тригонометрия в SQL
        // на каждую строку.
        var kilometresPerDegreeLongitude = SearchLocation.KILOMETRES_PER_DEGREE
            * Math.Cos(latitude * Math.PI / 180.0);

        // Промежуточная проекция с расстоянием: фильтр курсора и порядок ссылаются на её
        // член DistanceKm, и EF подставляет выражение расстояния в SQL сам. Проекция сразу
        // в BarberSearchRow здесь не годится — запись с коллекциями не транслируется
        // в предикат, и EF попытался бы собрать её на клиенте уже в WHERE.
        var rows = query.Select(profile => new
        {
            Profile = profile,
            // Минимум по активным салонам профиля: пустой набор (нет активного салона)
            // даёт NULL, а не ноль, поэтому барбер попадает в последнюю группу.
            DistanceKm = Context.BarberSalons
                .Where(link => link.BarberProfileId == profile.Id
                    && Context.Salons.Any(salon => salon.Id == link.SalonId
                        && salon.IsActive
                        && salon.ModerationStatus == SalonModerationStatus.Active))
                .Select(link => Context.Salons
                    .Where(salon => salon.Id == link.SalonId)
                    .Select(salon => new
                    {
                        DLat = (salon.Latitude - latitude)
                            * SearchLocation.KILOMETRES_PER_DEGREE,
                        DLon = (salon.Longitude - longitude) * kilometresPerDegreeLongitude
                    })
                    .Select(pair => (double?)Math.Sqrt(
                        (pair.DLat * pair.DLat) + (pair.DLon * pair.DLon)))
                    .First())
                .Min()
        });

        if (filter.Cursor is { } cursor)
        {
            if (cursor.DistanceKm is { } distance)
            {
                // Строки дальше курсора: сначала группа без расстояния (она всегда следующая
                // за любой строкой с расстоянием), затем строго большее расстояние, затем
                // тот же километраж и больший id.
                rows = rows.Where(row =>
                    row.DistanceKm == null
                    || row.DistanceKm > distance
                    || (row.DistanceKm == distance && row.Profile.Id.CompareTo(cursor.Id) > 0));
            }
            else
            {
                // Курсор внутри null-группы: она идёт последней и упорядочена по id.
                rows = rows.Where(row =>
                    row.DistanceKm == null && row.Profile.Id.CompareTo(cursor.Id) > 0);
            }
        }

        return rows
            // false (есть расстояние) — первым, null — последними.
            .OrderBy(row => row.DistanceKm == null)
            .ThenBy(row => row.DistanceKm)
            .ThenBy(row => row.Profile.Id)
            .Take(filter.Limit)
            .Select(row => new BarberSearchRow(
                row.Profile.Id,
                row.Profile.UserId,
                row.Profile.DisplayName.Value,
                row.Profile.Grade,
                row.Profile.YearsOfExperience.Value,
                row.Profile.Languages.ToList(),
                row.Profile.Rating,
                row.Profile.ReviewsCount,
                row.Profile.IsVerified,
                null,
                null,
                null,
                null,
                row.Profile.AdditionalServices.ToList(),
                null,
                row.DistanceKm));
    }

    /// <summary>
    /// Профили, у которых отпуск накрывает весь календарный день в поясе основного салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Окно чтения отпусков — <c>[date − 1 day 00:00 UTC, date + 2 days 00:00 UTC)</c>:
    /// любое реальное смещение (±14 ч) попадает внутрь, а строк <c>time_offs</c> немного.
    /// Пояс разрешается в C#: <c>AT TIME ZONE</c> по строке салона падает на исторических
    /// Windows-идентификаторах зон (D11).
    /// </para>
    /// <para>
    /// Профиль без основного салона или с неразрешимым поясом **не** исключается: прятать
    /// барбера из-за битой строки в данных нельзя (ловушка: «не прятать из-за неизвестного
    /// пояса»). Такой пропуск пишется в <c>LogDebug</c> — это не ошибка запроса.
    /// </para>
    /// </remarks>
    /// <param name="date">Локальная дата, на которую ищется барбер.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<Result<IReadOnlyList<Guid>, Failure>> GetDayBlockedProfileIdsAsync(
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        var windowStart = new DateTimeOffset(
            date.AddDays(-1).ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);
        var windowEnd = new DateTimeOffset(
            date.AddDays(2).ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var rows = await BuildDayBlockedTimeOffsQuery(Context, windowStart, windowEnd)
            .ToListAsync(cancellationToken);

        var blocked = new HashSet<Guid>();

        foreach (var row in rows)
        {
            if (!SalonTimeZone.TryResolve(row.TimeZoneId, out var zone))
            {
                _logger.LogDebug(
                    "Search date check skipped barber profile {BarberProfileId}: "
                    + "time zone '{TimeZoneId}' could not be resolved.",
                    row.BarberProfileId,
                    string.IsNullOrWhiteSpace(row.TimeZoneId) ? "(missing)" : row.TimeZoneId);

                continue;
            }

            var dayStart = SalonTimeZone.ToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
            var dayEnd = SalonTimeZone.ToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);

            if (dayStart is null || dayEnd is null)
            {
                _logger.LogDebug(
                    "Search date check skipped barber profile {BarberProfileId}: "
                    + "the local day boundary does not exist in time zone '{TimeZoneId}'.",
                    row.BarberProfileId,
                    row.TimeZoneId);

                continue;
            }

            if (row.StartAt <= dayStart.Value && row.EndAt >= dayEnd.Value)
            {
                blocked.Add(row.BarberProfileId);
            }
        }

        return blocked.ToList();
    }

    /// <summary>
    /// Пакетно вычисляет профили, у которых визит на <paramref name="date"/> в
    /// <paramref name="time"/> помещается в свободное окно хотя бы одного публичного салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// «Помещается» — это ровно семантика <see cref="SlotGrid.Fit"/>: эффективный рабочий день
    /// салона (исключение на дату важнее недельного шаблона, затем рамка
    /// <see cref="SalonHoursFrame.Apply"/>), отсутствие пересечения с отпуском и активной
    /// бронью, буфер профиля после визита и старт строго в будущем относительно
    /// <see cref="TimeProvider"/>. Старт не обязан совпадать с шагом сетки: клиент вправе
    /// запросить любое <c>HH:mm</c>, поэтому проверяется фактическое окно.
    /// </para>
    /// <para>
    /// Все чтения — фиксированный набор пакетных запросов по набору кандидатов (буферы,
    /// длительности услуг, публичные салоны с поясами, исключения на дату, недельный шаблон,
    /// часы салонов, отпуска и активные брони в окне <c>[date − 1 day, date + 2 days)</c> UTC).
    /// Ни одного запроса «на профиль»: N+1 на странице поиска был бы недопустим. Пояса
    /// разрешаются в C#, потому что <c>AT TIME ZONE</c> по строке падает на исторических
    /// Windows-идентификаторах (D11).
    /// </para>
    /// <para>
    /// Длительность: при заданном <paramref name="hairServiceId"/> — минимальная длительность
    /// активной пары «барбер — услуга» (уникальный индекс даёт не больше одной строки, но
    /// правило минимальной длительности безопаснее при ослаблении ограничения), иначе
    /// <see cref="Constants.DEFAULT_SLOT_DURATION_MINUTES"/>. Профиль без активной пары
    /// на выбранную услугу в выдачу не попадает.
    /// </para>
    /// <para>
    /// Стоимость: кандидаты — это весь публичный набор под остальные фильтры, поэтому скан
    /// линеен по числу видимых барберов, а не по размеру страницы. Индексов под этот проход
    /// нет: он читает уже суженный набор по <c>barber_profile_id</c> и <c>barber_salon_id</c>,
    /// а сортировка и пагинация остаются на прежнем keyset-индексе (backend/AGENT.md §15.2).
    /// </para>
    /// </remarks>
    /// <param name="candidateProfileIds">
    /// Публичные профили после остальных фильтров и правила отпуска на весь день.
    /// </param>
    /// <param name="date">Локальная дата салона.</param>
    /// <param name="time">Начало визита в стенных часах салона.</param>
    /// <param name="hairServiceId">
    /// Услуга справочника для длительности; <c>null</c> — длительность по умолчанию.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Идентификаторы доступных профилей; порядок не гарантирован.</returns>
    internal async Task<IReadOnlyList<Guid>> GetAvailableProfileIdsAsync(
        IReadOnlyCollection<Guid> candidateProfileIds,
        DateOnly date,
        TimeOnly time,
        Guid? hairServiceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidateProfileIds);

        if (candidateProfileIds.Count == 0)
        {
            return [];
        }

        var ids = candidateProfileIds as Guid[] ?? candidateProfileIds.ToArray();

        // Окно чтения — то же, что у фильтра по дате: любое реальное смещение (±14 ч)
        // попадает внутрь, а строк time_offs и активных броней немного.
        var windowStart = new DateTimeOffset(
            date.AddDays(-1).ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);
        var windowEnd = new DateTimeOffset(
            date.AddDays(2).ToDateTime(TimeOnly.MinValue),
            TimeSpan.Zero);

        var now = _timeProvider.GetUtcNow();

        // Пакет 1: буфер профиля. Он входит в правый стык окна и в занятость после визита.
        var bufferRows = await Context.BarberProfiles
            .AsNoTracking()
            .Where(profile => ids.Contains(profile.Id))
            .Select(profile => new { profile.Id, profile.BufferMinutes })
            .ToListAsync(cancellationToken);

        var bufferByProfile = bufferRows.ToDictionary(row => row.Id, row => row.BufferMinutes);

        // Пакет 2: длительность выбранной услуги (минимум, если строк несколько).
        var durationByProfile = new Dictionary<Guid, int>();

        if (hairServiceId is { } requestedHairServiceId)
        {
            var serviceRows = await Context.BarberServices
                .AsNoTracking()
                .Where(service => ids.Contains(service.BarberProfileId)
                                  && service.HairServiceId == requestedHairServiceId
                                  && service.IsActive)
                .Select(service => new { service.BarberProfileId, service.DurationMinutes })
                .ToListAsync(cancellationToken);

            foreach (var row in serviceRows.OrderBy(row => row.DurationMinutes))
            {
                durationByProfile.TryAdd(row.BarberProfileId, row.DurationMinutes);
            }
        }

        // Пакет 3: публичные салоны кандидатов и их пояса. Условия видимости те же, что
        // у фильтров города и даты: проверяются все салоны, а не только основной.
        var salonLinks = await (
            from link in Context.BarberSalons.AsNoTracking()
            join salon in Context.Salons.AsNoTracking() on link.SalonId equals salon.Id
            where ids.Contains(link.BarberProfileId)
                  && salon.IsActive
                  && salon.ModerationStatus == SalonModerationStatus.Active
            select new
            {
                link.BarberProfileId,
                BarberSalonId = link.Id,
                link.SalonId,
                salon.TimeZoneId
            }).ToListAsync(cancellationToken);

        if (salonLinks.Count == 0)
        {
            return [];
        }

        var salonLinkIds = salonLinks.Select(link => link.BarberSalonId).ToArray();
        var salonIds = salonLinks.Select(link => link.SalonId).Distinct().ToArray();
        var dayOfWeek = date.DayOfWeek;

        // Пакет 4: исключения на дату. Выходной отменяет недельный шаблон, свои часы
        // заменяют его границы — то же правило, что в GetSlotContextCoreAsync.
        var overrides = await Context.ScheduleOverrides
            .AsNoTracking()
            .Where(entry => salonLinkIds.Contains(entry.BarberSalonId) && entry.Date == date)
            .Select(entry => new
            {
                entry.BarberSalonId,
                entry.IsDayOff,
                entry.StartTime,
                entry.EndTime
            })
            .ToListAsync(cancellationToken);

        // Пакет 5: недельный шаблон нужного дня. Строка-выходной сюда не попадает: она
        // означает «не работает», а не «работает с 00:00».
        var schedules = await Context.WorkingSchedules
            .AsNoTracking()
            .Where(entry => salonLinkIds.Contains(entry.BarberSalonId)
                            && entry.DayOfWeek == dayOfWeek
                            && !entry.IsDayOff)
            .Select(entry => new { entry.BarberSalonId, entry.StartTime, entry.EndTime })
            .ToListAsync(cancellationToken);

        // Пакет 6: часы салонов — рамка поверх окна мастера (решение #2).
        var salonHours = await BuildSalonHoursBatchQuery(Context, salonIds)
            .ToListAsync(cancellationToken);

        // Пакет 7: отпуска кандидатов в окне вокруг даты.
        var timeOffs = await Context.TimeOffs
            .AsNoTracking()
            .Where(timeOff => ids.Contains(timeOff.BarberProfileId)
                              && timeOff.StartAt < windowEnd
                              && timeOff.EndAt > windowStart)
            .Select(timeOff => new
            {
                timeOff.BarberProfileId,
                timeOff.StartAt,
                timeOff.EndAt
            })
            .ToListAsync(cancellationToken);

        // Пакет 8: активные брони — тот же предикат, что у BookingRepository.GetActiveByBarberAsync:
        // Pending/Confirmed занимают время, отменённые и завершённые — нет.
        var bookings = await Context.Bookings
            .AsNoTracking()
            .Where(booking => ids.Contains(booking.BarberProfileId)
                              && (booking.Status == BookingStatus.Pending
                                  || booking.Status == BookingStatus.Confirmed)
                              && booking.StartAt < windowEnd
                              && windowStart < booking.EndAt)
            .Select(booking => new
            {
                booking.BarberProfileId,
                booking.StartAt,
                booking.EndAt
            })
            .ToListAsync(cancellationToken);

        // Дальше — только память: строк немного, а join-ы в SQL размножили бы отпуска
        // и брони на каждый салон профиля.
        var linksByProfile = salonLinks
            .GroupBy(link => link.BarberProfileId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var overridesByLink = overrides
            .GroupBy(entry => entry.BarberSalonId)
            .ToDictionary(group => group.Key, group => group.First());

        var schedulesByLink = schedules
            .GroupBy(entry => entry.BarberSalonId)
            .ToDictionary(group => group.Key, group => group.First());

        var hoursBySalon = salonHours
            .GroupBy(row => row.SalonId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(row => new SalonHoursRow(
                        row.DayOfWeek,
                        row.IsDayOff,
                        row.StartTime,
                        row.EndTime))
                    .ToArray());

        var timeOffsByProfile = timeOffs
            .GroupBy(row => row.BarberProfileId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<TimeOffInterval>)group
                    .Select(row => new TimeOffInterval(row.StartAt, row.EndAt))
                    .ToList());

        var bookingsByProfile = bookings
            .GroupBy(row => row.BarberProfileId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<BusyInterval>)group
                    .Select(row => new BusyInterval(row.StartAt, row.EndAt))
                    .ToList());

        var available = new List<Guid>();

        foreach (var profileId in ids)
        {
            if (!linksByProfile.TryGetValue(profileId, out var links))
            {
                continue;
            }

            var durationMinutes = Constants.DEFAULT_SLOT_DURATION_MINUTES;

            if (hairServiceId is not null
                && !durationByProfile.TryGetValue(profileId, out durationMinutes))
            {
                continue;
            }

            var bufferMinutes = bufferByProfile.GetValueOrDefault(profileId);

            // Конец чужой брони расширен на буфер — тот же приём, что в GetBarberSlotsHandler:
            // перерыв после визита тоже занят, иначе поиск предложил бы время встык.
            var busy = bookingsByProfile.GetValueOrDefault(profileId) is { } profileBookings
                ? profileBookings
                    .Select(interval => new BusyInterval(
                        interval.StartAt,
                        interval.EndAt.AddMinutes(bufferMinutes)))
                    .ToList()
                : [];

            var profileTimeOffs = timeOffsByProfile.GetValueOrDefault(profileId) ?? [];

            foreach (var link in links)
            {
                if (!SalonTimeZone.TryResolve(link.TimeZoneId, out var timeZone))
                {
                    _logger.LogDebug(
                        "Search time check skipped barber profile {BarberProfileId} in salon {SalonId}: "
                        + "time zone '{TimeZoneId}' could not be resolved.",
                        profileId,
                        link.SalonId,
                        string.IsNullOrWhiteSpace(link.TimeZoneId) ? "(missing)" : link.TimeZoneId);

                    continue;
                }

                var isWorkingDay = false;
                var startTime = default(TimeOnly);
                var endTime = default(TimeOnly);

                if (overridesByLink.TryGetValue(link.BarberSalonId, out var dateOverride))
                {
                    isWorkingDay = !dateOverride.IsDayOff;
                    startTime = dateOverride.StartTime;
                    endTime = dateOverride.EndTime;
                }
                else if (schedulesByLink.TryGetValue(link.BarberSalonId, out var schedule))
                {
                    isWorkingDay = true;
                    startTime = schedule.StartTime;
                    endTime = schedule.EndTime;
                }

                if (!BarberSearchAvailability.IsVisitAvailable(
                        date,
                        time,
                        timeZone,
                        isWorkingDay,
                        startTime,
                        endTime,
                        hoursBySalon.GetValueOrDefault(link.SalonId) ?? [],
                        durationMinutes,
                        bufferMinutes,
                        profileTimeOffs,
                        busy,
                        now))
                {
                    continue;
                }

                available.Add(profileId);
                break;
            }
        }

        return available;
    }

    /// <summary>
    /// Запрос отпусков, которые могут накрыть локальный день, вместе с поясом основного салона.
    /// </summary>
    /// <remarks>
    /// Окно <c>[date − 1 day 00:00 UTC, date + 2 days 00:00 UTC)</c> покрывает любое реальное
    /// смещение (до ±14 ч). Дата рождения строки — <c>time_offs</c>; join к основному салону
    /// нужен только ради пояса. Вынесено в <c>internal static</c>, чтобы unit-тест проверил
    /// трансляцию через <c>ToQueryString()</c> без базы (backend/AGENT.md §5.4).
    /// </remarks>
    internal static IQueryable<DayBlockedTimeOffRow> BuildDayBlockedTimeOffsQuery(
        ApplicationDbContext context,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd)
    {
        ArgumentNullException.ThrowIfNull(context);

        return from timeOff in context.TimeOffs.AsNoTracking()
               join link in context.BarberSalons.AsNoTracking()
                   on timeOff.BarberProfileId equals link.BarberProfileId
               join salon in context.Salons.AsNoTracking()
                   on link.SalonId equals salon.Id
               where link.IsPrimary
                     && timeOff.StartAt < windowEnd
                     && windowStart < timeOff.EndAt
               select new DayBlockedTimeOffRow(
                   timeOff.BarberProfileId,
                   timeOff.StartAt,
                   timeOff.EndAt,
                   salon.TimeZoneId);
    }

    /// <summary>
    /// Строка чтения отпусков для фильтра поиска по дате.
    /// </summary>
    internal sealed record DayBlockedTimeOffRow(
        Guid BarberProfileId,
        DateTimeOffset StartAt,
        DateTimeOffset EndAt,
        string TimeZoneId);

    /// <summary>
    /// Плоская строка keyset-выдачи поиска до догрузки салона и аватара.
    /// </summary>
    /// <remarks>
    /// <see cref="UserId"/> нужен только для второго запроса за аватаром и в контракт не попадает:
    /// иначе идентификатор владельца утёк бы в JSON, где его нет ни у одной строки выдачи.
    /// <see cref="DistanceKm"/> заполнен только в гео-режиме: расстояние до ближайшего активного
    /// салона либо <c>null</c>, если координаты не переданы или активного салона нет.
    /// </remarks>
    internal sealed record BarberSearchRow(
        Guid Id,
        Guid UserId,
        string DisplayName,
        Grade Grade,
        int YearsOfExperience,
        IReadOnlyList<Language> Languages,
        decimal? Rating,
        int ReviewsCount,
        bool IsVerified,
        Guid? PrimarySalonId,
        string? PrimarySalonName,
        string? City,
        PlaceKind? PrimaryPlaceKind,
        IReadOnlyList<string> AdditionalServices,
        string? AvatarUrl,
        double? DistanceKm);

    /// <summary>
    /// Строит второй запрос поиска: аватары владельцев страницы по уже урезанному набору id.
    /// </summary>
    /// <remarks>
    /// Тернарник маски — то же правило, что в <see cref="AvatarVisibility.IsPublic"/>, но здесь
    /// он проецируется парой «владелец — аватар»: фильтровать и соединять спроецированную
    /// запись EF Core не умеет, поэтому наборный запрос держит маску у себя. Заблокированный
    /// или неодобренный кадр не выпадает из выдачи, но его <c>AvatarUrl</c> приходит <c>null</c>.
    /// Фильтра <c>WHERE …</c> по видимости здесь нет сознательно — иначе сломались бы счётчики
    /// и keyset-выдача.
    /// </remarks>
    /// <param name="context">Контекст базы.</param>
    /// <param name="userIds">Идентификаторы владельцев страницы.</param>
    internal static IQueryable<BarberSearchAvatarRow> BuildSearchAvatarsQuery(
        ApplicationDbContext context,
        Guid[] userIds)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Users
            .AsNoTracking()
            .Where(user => userIds.Contains(user.Id))
            .Select(user => new BarberSearchAvatarRow(
                user.Id,
                user.IsAvatarBlocked
                    || user.AvatarModerationStatus != PhotoModerationStatus.Approved
                    ? null
                    : user.AvatarUrl));
    }

    /// <summary>
    /// Плоская строка второго запроса поиска: владелец и уже замаскированный аватар.
    /// </summary>
    /// <remarks>
    /// <see cref="UserId"/> нужен только для словаря и в контракт не попадает.
    /// </remarks>
    internal sealed record BarberSearchAvatarRow(Guid UserId, string? AvatarUrl);

    /// <summary>
    /// Предикаты публичного поиска: видимость, фильтры и keyset-курсор.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вынесено из <see cref="SearchAsync"/>, чтобы unit-тест мог проверить трансляцию
    /// через <c>ToQueryString()</c> без базы. Подстрока дополнительной услуги обязана стать
    /// <c>EXISTS (SELECT 1 FROM unnest(additional_services) … WHERE … ILIKE …)</c>, а не
    /// клиентской фильтрацией: иначе keyset-пагинация вернула бы неполную выдачу.
    /// </para>
    /// <para>
    /// Предикаты соответствуют фильтрам <see cref="BarberSearchFilter"/>: город, тип заведения
    /// (<c>salons.type</c>), специализация, услуга, дополнительная услуга, дата, доступность
    /// по времени и курсор. Условия публичности салона (<c>is_active</c>,
    /// <c>moderation_status</c>) общие у фильтров города, типа заведения и даты: проверяются
    /// все салоны барбера, а не только основной. Язык в поиске больше не фильтруется:
    /// <see cref="BarberSearchFilter"/> такого поля не имеет, а коллекция
    /// <c>barber_profiles.languages</c> остаётся только в ответе.
    /// </para>
    /// <para>
    /// Доступность по времени приходит уже посчитанной в
    /// <see cref="BarberSearchFilter.AvailableProfileIds"/>: сам расчёт свободных окон —
    /// это отдельный пакетный проход в <see cref="SearchAsync"/>, потому что ему нужны
    /// часовые пояса салонов и правила <c>SlotGrid</c>, которые в SQL не выразить.
    /// </para>
    /// </remarks>
    /// <param name="query">Исходный запрос профилей.</param>
    /// <param name="filter">Разобранные фильтры.</param>
    /// <param name="blockedProfileIds">
    /// Профили, накрытые отпуском на весь локальный день основного салона (D10). Пустой список
    /// и <c>null</c> значат «предикат не добавлять»: <c>NOT (… ANY (пусто))</c> был бы лишним
    /// параметром в плане (ловушка #4).
    /// </param>
    internal IQueryable<BarberProfile> ApplySearchFilters(
        IQueryable<BarberProfile> query,
        BarberSearchFilter filter,
        IReadOnlyCollection<Guid>? blockedProfileIds = null)
    {
        // Только публичная выдача: активный и подтверждённый профиль.
        query = query.Where(profile => profile.IsActive && profile.IsVerified);

        if (!string.IsNullOrWhiteSpace(filter.City))
        {
            var city = filter.City.Trim();

            // Город — свойство салона, а не профиля. EXISTS по связи (барбер, салон)
            // не размножает строки профиля, в отличие от JOIN.
            query = query.Where(profile => Context.BarberSalons.Any(link =>
                link.BarberProfileId == profile.Id
                && Context.Salons.Any(salon =>
                    salon.Id == link.SalonId
                    && salon.IsActive
                    && salon.ModerationStatus == SalonModerationStatus.Active
                    && salon.City == city)));
        }

        if (filter.SalonType is { } salonType)
        {
            // Тип заведения — тоже свойство салона. EXISTS по всем связям барбера, а не
            // только по основной: барбер, работающий в барбершопе и салоне красоты, должен
            // находиться по обоим типам. Условия публичности салона те же, что у города.
            query = query.Where(profile => Context.BarberSalons.Any(link =>
                link.BarberProfileId == profile.Id
                && Context.Salons.Any(salon =>
                    salon.Id == link.SalonId
                    && salon.IsActive
                    && salon.ModerationStatus == SalonModerationStatus.Active
                    && salon.Type == salonType)));
        }

        if (filter.SpecializationId is { } specializationId)
        {
            query = query.Where(profile => Context.BarberSpecializations.Any(link =>
                link.BarberProfileId == profile.Id
                && link.SpecializationId == specializationId));
        }

        if (filter.HairServiceId is { } hairServiceId)
        {
            query = query.Where(profile => Context.BarberServices.Any(service =>
                service.BarberProfileId == profile.Id
                && service.HairServiceId == hairServiceId
                && service.IsActive));
        }

        if (!string.IsNullOrWhiteSpace(filter.AdditionalService))
        {
            // Дополнительные услуги — свободный список, поэтому ищем подстроку, а не
            // точное значение: «бород» находит «Оформление бороды». EF Core 10 переводит
            // `Any` по primitive collection в `EXISTS (SELECT 1 FROM unnest(...))`, так
            // что профиль не материализуется. Спецсимволы `%`, `_`, `\` экранируются:
            // иначе «100%» находило бы всё.
            var additionalServicePattern = BuildSearchPattern(filter.AdditionalService);

            query = query.Where(profile => profile.AdditionalServices.Any(service =>
                EF.Functions.ILike(service, additionalServicePattern, "\\")));
        }

        if (filter.Date is { } date)
        {
            var dayOfWeek = date.DayOfWeek;

            // Дата — это не «день недели сам по себе», а эффективный день в конкретном салоне.
            // Раньше здесь стояло `WorkingSchedules.Any(DayOfWeek == date && !IsDayOff)` — это
            // был дефект: барбер с выходным исключением или отпуском продолжал показываться
            // в поиске как «работает в этот день». Правило: исключение важнее шаблона, а профиль
            // виден, если рабочий день хотя бы в одном активном салоне (D9). Конкретные
            // свободные интервалы по-прежнему считает /slots.
            query = query.Where(profile => Context.BarberSalons.Any(link =>
                link.BarberProfileId == profile.Id
                && Context.Salons.Any(salon => salon.Id == link.SalonId
                    && salon.IsActive
                    && salon.ModerationStatus == SalonModerationStatus.Active)
                && (
                    Context.ScheduleOverrides.Any(entry =>
                        entry.BarberSalonId == link.Id && entry.Date == date && !entry.IsDayOff)
                    || (Context.WorkingSchedules.Any(schedule =>
                            schedule.BarberSalonId == link.Id
                            && schedule.DayOfWeek == dayOfWeek
                            && !schedule.IsDayOff)
                        && !Context.ScheduleOverrides.Any(entry =>
                            entry.BarberSalonId == link.Id && entry.Date == date)))));

            if (blockedProfileIds is { Count: > 0 })
            {
                // Отпуск основного салона на весь локальный день (D10). Пустой список сюда
                // не доходит: вызывающий оставляет его пустым, и предикат не добавляется.
                query = query.Where(profile => !blockedProfileIds.Contains(profile.Id));
            }
        }

        if (filter.AvailableProfileIds is { } availableProfileIds)
        {
            // Пакетный расчёт доступности уже выполнен в SearchAsync; здесь остаётся только
            // предикат по готовым идентификаторам, чтобы keyset-запрос остался одним SQL.
            // Пустой список — это «не подходит ни один профиль», а не «фильтр не задан»:
            // `WHERE FALSE` обязателен, иначе EF пропустил бы Contains и вернул всю выдачу.
            query = availableProfileIds.Count == 0
                ? query.Where(_ => false)
                : query.Where(profile => availableProfileIds.Contains(profile.Id));
        }

        if (filter.Cursor is { } cursor && filter.Location is null)
        {
            // Курсор гео-режима фильтрует по расстоянию и применяется после проекции,
            // в BuildDistanceSearchRowsQuery: здесь порядок рейтинговый, и смысл ключей другой.
            if (cursor.Rating is null)
            {
                // null-рейтинг — последняя группа: продолжаем внутри неё по возрастанию id.
                query = query.Where(profile =>
                    profile.Rating == null
                    && profile.Id.CompareTo(cursor.Id) > 0);
            }
            else
            {
                var rating = cursor.Rating.Value;

                // Барберы с рейтингом: строго меньший рейтинг, либо тот же рейтинг
                // и больший id. null-рейтинг идёт после всех ненулевых.
                query = query.Where(profile =>
                    profile.Rating == null
                    || profile.Rating < rating
                    || (profile.Rating == rating && profile.Id.CompareTo(cursor.Id) > 0));
            }
        }

        return query;
    }

    /// <summary>
    /// Подсказки фильтра «дополнительные услуги»: различные значения из видимых профилей.
    /// </summary>
    /// <remarks>
    /// Список собирается тем же предикатом видимости, что и поиск: предлагать значение,
    /// которого нет ни в одной выдаче, бессмысленно. <c>SelectMany</c> по primitive collection
    /// переводится в <c>JOIN LATERAL unnest(additional_services)</c>, <c>DISTINCT</c> схлопывает
    /// одинаковые строки разных барберов. Лимит ограничивает выпадающий список: подсказка —
    /// не справочник, и подсказка длиннее 100 строк всё равно не читается.
    /// </remarks>
    public async Task<Result<IReadOnlyList<string>, Failure>> GetAdditionalServicesAsync(
        CancellationToken cancellationToken = default)
    {
        var values = await BuildAdditionalServicesQuery(Context.BarberProfiles.AsNoTracking())
            .ToListAsync(cancellationToken);

        return values;
    }

    /// <summary>
    /// Запрос подсказок фильтра «дополнительные услуги».
    /// </summary>
    /// <remarks>
    /// Предикат видимости тот же, что у поиска. <c>SelectMany</c> по primitive collection
    /// переводится в <c>JOIN LATERAL unnest(additional_services)</c>, <c>DISTINCT</c>
    /// схлопывает одинаковые строки разных барберов. Вынесено статическим, чтобы тест
    /// проверил трансляцию через <c>ToQueryString()</c> без базы.
    /// </remarks>
    internal static IQueryable<string> BuildAdditionalServicesQuery(
        IQueryable<BarberProfile> profiles)
        => profiles
            .Where(profile => profile.IsActive && profile.IsVerified)
            .SelectMany(profile => profile.AdditionalServices)
            .Distinct()
            .OrderBy(service => service)
            .Take(ADDITIONAL_SERVICE_SUGGESTION_LIMIT);

    public async Task<Result<IReadOnlyList<AdminBarberResponse>, Failure>> GetAdminPageAsync(
        AdminBarberStatus status,
        string? search,
        AdminBarberCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.AdminBarber.PageLimitInvalid,
                Messages.PAGE_LIMIT_NOT_POSITIVE,
                nameof(limit)));
        }

        var rows = await BuildAdminBarbersQuery(Context, status, search, cursor, limit)
            .ToListAsync(cancellationToken);

        return rows;
    }

    /// <summary>
    /// Сколько профилей ждёт подтверждения — ровно <see cref="AdminBarberStatus.Pending"/>.
    /// </summary>
    /// <remarks>
    /// Предикат <c>is_verified = false</c> и <b>без</b> <c>is_active</c>: очередь «На проверке»
    /// в <c>BuildAdminBarbersQuery</c> фильтрует так же, а <c>is_active</c> спрятал бы
    /// неподтверждённый профиль, выключенный из поиска, и число разошлось бы с разделом.
    /// </remarks>
    public async Task<Result<int, Failure>> CountPendingAsync(
        CancellationToken cancellationToken = default)
    {
        var count = await Context.BarberProfiles
            .AsNoTracking()
            .CountAsync(profile => !profile.IsVerified, cancellationToken);

        return Result.Success<int, Failure>(count);
    }

    /// <summary>
    /// Страница очереди портфолио: только <c>Pending</c>-фотографии, FIFO по <c>created_at</c>.
    /// </summary>
    /// <remarks>
    /// Предикат, порядок и курсор вынесены в <see cref="BuildAdminPortfolioPhotosQuery"/>:
    /// тест проверяет трансляцию через <c>ToQueryString()</c> без базы, а счётчик сводки
    /// использует то же условие (<see cref="CountPendingPortfolioPhotosAsync"/>).
    /// </remarks>
    public async Task<Result<IReadOnlyList<AdminPortfolioPhotoResponse>, Failure>>
        GetAdminPortfolioPhotosPageAsync(
            AdminPhotoCursor? cursor,
            string? search,
            int limit,
            CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return new Failure(Error.Validation(
                ApiErrorCodes.AdminPhotos.PageLimitInvalid,
                Messages.PAGE_LIMIT_NOT_POSITIVE,
                nameof(limit)));
        }

        var rows = await BuildAdminPortfolioPhotosQuery(Context, search, cursor, limit)
            .ToListAsync(cancellationToken);

        return rows;
    }

    /// <summary>
    /// Строит очередь портфолио: предикат <c>Pending</c>, поиск по имени барбера и email
    /// владельца, keyset-курсор и FIFO-порядок по <c>created_at, id</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отдельной метки поступления у фотографии нет: кадр создаётся сразу в очередь, поэтому
    /// FIFO строится по <c>created_at</c>. Скрытие владельцем и административная блокировка
    /// статус не меняют — такие кадры остаются в очереди, пока администратор их не проверит.
    /// </para>
    /// <para>
    /// Навигации между агрегатами нет, поэтому имя барбера и email владельца берутся явными
    /// join'ами. Поиск использует общий <see cref="LikePattern"/>: «%», «_» и «\» остаются
    /// литералами. URL и подпись отдаются сырыми: администратор проверяет сам кадр.
    /// </para>
    /// </remarks>
    /// <param name="context">Контекст базы.</param>
    /// <param name="search">Поиск по имени барбера или email владельца; <c>null</c> — без фильтра.</param>
    /// <param name="cursor">Позиция продолжения или <c>null</c> для первой страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    internal static IQueryable<AdminPortfolioPhotoResponse> BuildAdminPortfolioPhotosQuery(
        ApplicationDbContext context,
        string? search = null,
        AdminPhotoCursor? cursor = null,
        int? limit = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var photos = WherePendingPortfolioPhoto(context.PortfolioPhotos.AsNoTracking());

        var query = from photo in photos
                    join profile in context.BarberProfiles.AsNoTracking()
                        on photo.BarberProfileId equals profile.Id
                    join user in context.Users.AsNoTracking()
                        on profile.UserId equals user.Id
                    select new
                    {
                        photo,
                        profile,
                        user
                    };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = LikePattern.Contains(search);

            query = query.Where(row =>
                EF.Functions.ILike(row.profile.DisplayName.Value, pattern, "\\")
                || EF.Functions.ILike((string)row.user.Email, pattern, "\\"));
        }

        if (cursor is { } position)
        {
            query = query.Where(row =>
                row.photo.CreatedAt > position.SubmittedAt
                || (row.photo.CreatedAt == position.SubmittedAt
                    && row.photo.Id.CompareTo(position.Id) > 0));
        }

        var ordered = query
            .OrderBy(row => row.photo.CreatedAt)
            .ThenBy(row => row.photo.Id);

        var paged = limit is { } take ? ordered.Take(take) : ordered;

        return paged.Select(row => new AdminPortfolioPhotoResponse(
            row.photo.Id,
            row.photo.BarberProfileId,
            row.profile.DisplayName.Value,
            (string)row.user.Email,
            row.photo.Url,
            row.photo.Description,
            row.photo.IsPublished,
            row.photo.ModerationStatus,
            row.photo.CreatedAt));
    }

    /// <summary>
    /// Предикат очереди портфолио: только <c>Pending</c>-фотографии.
    /// </summary>
    /// <remarks>
    /// Один метод на чтение очереди и счётчик сводки: <c>IsPublished</c> и <c>IsBlocked</c>
    /// статус не меняют и в условие не входят. Если условия разойдутся, число в сводке
    /// перестанет совпадать с размером вкладки «Портфолио».
    /// </remarks>
    /// <param name="photos">Фотографии без отслеживания.</param>
    internal static IQueryable<PortfolioPhoto> WherePendingPortfolioPhoto(
        IQueryable<PortfolioPhoto> photos)
    {
        ArgumentNullException.ThrowIfNull(photos);

        return photos.Where(photo => photo.ModerationStatus == PhotoModerationStatus.Pending);
    }

    /// <summary>
    /// Сколько работ портфолио ждёт проверки — ровно предикат очереди.
    /// </summary>
    /// <remarks>
    /// Условие совпадает с <see cref="BuildAdminPortfolioPhotosQuery"/>:
    /// <c>moderation_status = Pending</c>. Скрытие владельцем и блокировка статус не меняют,
    /// поэтому добавление <c>is_published</c> или <c>is_blocked</c> разошлось бы с размером
    /// вкладки «Портфолио».
    /// </remarks>
    public async Task<Result<int, Failure>> CountPendingPortfolioPhotosAsync(
        CancellationToken cancellationToken = default)
    {
        var count = await WherePendingPortfolioPhoto(
                Context.PortfolioPhotos.AsNoTracking())
            .CountAsync(cancellationToken);

        return Result.Success<int, Failure>(count);
    }

    public async Task<Result<AdminBarberDetailResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var row = await BuildAdminBarberDetailQuery(Context, id)
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.BarberProfile.NotFound,
                $"Barber profile '{id}' was not found.",
                id));
        }

        // Второй запрос вместо Include в проекции: карточка уже считает счётчики
        // подзапросами, а фотографии нужны отсортированными и одним плоским списком.
        var photos = await LoadAdminPhotosAsync(id, cancellationToken);

        return ToAdminDetailResponse(row, photos);
    }

    /// <summary>
    /// Все фотографии профиля для админской карточки: скрытые и заблокированные тоже.
    /// </summary>
    /// <remarks>
    /// Читается без отслеживания, порядок — <c>SortOrder</c>, затем <c>CreatedAt</c>:
    /// администратор должен видеть тот же порядок, что и владелец в кабинете.
    /// </remarks>
    private async Task<IReadOnlyList<BarberProfilePhotoResponse>> LoadAdminPhotosAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken)
    {
        var photos = await Context.PortfolioPhotos
            .AsNoTracking()
            .Where(photo => photo.BarberProfileId == barberProfileId)
            .OrderBy(photo => photo.SortOrder)
            .ThenBy(photo => photo.CreatedAt)
            .Select(photo => new BarberProfilePhotoResponse(
                photo.Id,
                photo.Url,
                photo.ThumbnailUrl,
                photo.Description,
                photo.SortOrder,
                photo.IsPublished,
                photo.IsBlocked,
                photo.ModerationStatus,
                photo.RejectionReason))
            .ToListAsync(cancellationToken);

        // Адрес миниатюры вычисляется уже после материализации: SQL-проекция не умеет
        // конкатенацию с проверкой префикса, а поле задаётся по URL, а не по колонке.
        return [.. photos.Select(PhotoThumbnails.Of)];
    }

    /// <summary>
    /// Админская карточка барбера: профиль, владелец и счётчики готовности.
    /// </summary>
    /// <remarks>
    /// Коллекции агрегата не загружаются: услуги, салоны, фото и рабочие дни считаются
    /// подзапросами <c>COUNT</c>, поэтому карточка остаётся одним SQL-запросом.
    /// Рабочие дни схлопываются в дни недели: чек-листу нужен ответ «сколько разных дней
    /// расписано», а не число строк расписания по всем салонам. Счётчик фотографий
    /// считает только видимые и одобренные (<c>ModerationStatus == Approved &amp;&amp;
    /// IsPublished &amp;&amp; !IsBlocked</c>): чек-лист отражает публичную карточку, а не
    /// строки в БД.
    /// </remarks>
    internal static IQueryable<AdminBarberDetailRow> BuildAdminBarberDetailQuery(
        ApplicationDbContext context,
        Guid id)
    {
        ArgumentNullException.ThrowIfNull(context);

        return from profile in context.BarberProfiles.AsNoTracking()
               join user in context.Users.AsNoTracking() on profile.UserId equals user.Id
               where profile.Id == id
               select new AdminBarberDetailRow(
                   profile.Id,
                   profile.UserId,
                   profile.DisplayName.Value,
                   (string)user.Email,
                   user.PhoneNumber == null ? null : user.PhoneNumber.Value,
                   user.AvatarUrl,
                   profile.Grade,
                   profile.Bio,
                   profile.YearsOfExperience.Value,
                   profile.Rating,
                   profile.ReviewsCount,
                   profile.IsActive,
                   profile.IsVerified,
                   user.IsEmailVerified,
                   context.BarberServices.Count(
                       service => service.BarberProfileId == profile.Id),
                   context.BarberSalons.Count(
                       link => link.BarberProfileId == profile.Id),
                   context.WorkingSchedules
                       .Where(schedule => !schedule.IsDayOff
                           && context.BarberSalons.Any(link =>
                               link.Id == schedule.BarberSalonId
                               && link.BarberProfileId == profile.Id))
                       .Select(schedule => schedule.DayOfWeek)
                       .Distinct()
                       .Count(),
                   context.PortfolioPhotos.Count(
                       photo => photo.BarberProfileId == profile.Id
                                && photo.ModerationStatus == PhotoModerationStatus.Approved
                                && photo.IsPublished
                                && !photo.IsBlocked),
                   profile.CreatedAt,
                   profile.UpdatedAt,
                   user.IsAvatarBlocked,
                   user.AvatarModerationStatus,
                   user.AvatarRejectionReason);
    }

    private static AdminBarberDetailResponse ToAdminDetailResponse(
        AdminBarberDetailRow row,
        IReadOnlyList<BarberProfilePhotoResponse> photos)
        => new(
            row.Id,
            row.UserId,
            row.DisplayName,
            row.Email,
            row.PhoneNumber,
            row.AvatarUrl,
            row.Grade,
            row.Bio,
            row.YearsOfExperience,
            row.Rating,
            row.ReviewsCount,
            row.IsActive,
            row.IsVerified,
            new AdminBarberReadinessResponse(
                IsProfileFilled: !string.IsNullOrWhiteSpace(row.Bio)
                    && row.YearsOfExperience > 0,
                IsEmailVerified: row.IsEmailVerified,
                ServicesCount: row.ServicesCount,
                SalonsCount: row.SalonsCount,
                ScheduleDaysCount: row.ScheduleDaysCount,
                PhotosCount: row.PhotosCount),
            row.CreatedAt,
            row.UpdatedAt,
            photos,
            row.IsAvatarBlocked,
            row.AvatarModerationStatus,
            row.AvatarRejectionReason);

    /// <summary>
    /// Админская выборка барберов: профиль, владелец, поиск и курсор.
    /// </summary>
    /// <remarks>
    /// Отдельный <c>join</c> по пользователю нужен для email: навигации между агрегатами
    /// в домене нет. Поиск идёт по имени профиля и email владельца через <c>ILIKE</c>:
    /// регистр не важен, служебные символы шаблона экранируются, чтобы «%» в запросе
    /// не превращался в «найти всё». Направление сортировки задаёт статус.
    /// </remarks>
    internal static IQueryable<AdminBarberResponse> BuildAdminBarbersQuery(
        ApplicationDbContext context,
        AdminBarberStatus status = AdminBarberStatus.All,
        string? search = null,
        AdminBarberCursor? cursor = null,
        int? limit = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var users = context.Users
            .AsNoTracking()
            .Select(user => new
            {
                user.Id,
                Email = (string)user.Email,
                user.AvatarUrl,
                user.IsAvatarBlocked,
                user.AvatarModerationStatus
            });

        var joined = from profile in context.BarberProfiles.AsNoTracking()
                     join user in users on profile.UserId equals user.Id
                     select new
                     {
                         profile,
                         user
                     };

        switch (status)
        {
            case AdminBarberStatus.Pending:
                joined = joined.Where(row => !row.profile.IsVerified);
                break;
            case AdminBarberStatus.Hidden:
                joined = joined.Where(row => !row.profile.IsActive);
                break;
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = BuildSearchPattern(search);

            joined = joined.Where(row =>
                EF.Functions.ILike(row.profile.DisplayName.Value, pattern, "\\")
                || EF.Functions.ILike((string)row.user.Email, pattern, "\\"));
        }

        // Очередь проверки — FIFO: профиль, который ждёт дольше, стоит выше. Остальные
        // списки — свежими сверху, как админский список опубликованных отзывов.
        var descending = status != AdminBarberStatus.Pending;

        if (cursor is { } position)
        {
            joined = descending
                ? joined.Where(row =>
                    row.profile.CreatedAt < position.CreatedAt
                    || (row.profile.CreatedAt == position.CreatedAt
                        && row.profile.Id.CompareTo(position.Id) > 0))
                : joined.Where(row =>
                    row.profile.CreatedAt > position.CreatedAt
                    || (row.profile.CreatedAt == position.CreatedAt
                        && row.profile.Id.CompareTo(position.Id) > 0));
        }

        var ordered = descending
            ? joined
                .OrderByDescending(row => row.profile.CreatedAt)
                .ThenBy(row => row.profile.Id)
            : joined
                .OrderBy(row => row.profile.CreatedAt)
                .ThenBy(row => row.profile.Id);

        var paged = limit is { } take ? ordered.Take(take) : ordered;

        return paged.Select(row => new AdminBarberResponse(
            row.profile.Id,
            row.profile.DisplayName.Value,
            (string)row.user.Email,
            row.profile.Grade,
            row.profile.Rating,
            row.profile.ReviewsCount,
            row.profile.IsActive,
            row.profile.IsVerified,
            row.profile.CreatedAt,
            row.profile.UpdatedAt,
            row.user.AvatarUrl,
            row.user.IsAvatarBlocked,
            row.user.AvatarModerationStatus));
    }

    /// <summary>
    /// Шаблон <c>ILIKE</c> для поиска по имени и email.
    /// </summary>
    /// <remarks>
    /// <c>%</c>, <c>_</c> и <c>\</c> из пользовательского запроса экранируются: иначе поиск
    /// «100%» находил бы всё, а «_» работал бы как любой одиночный символ.
    /// </remarks>
    private static string BuildSearchPattern(string search)
        => "%" + search
            .Trim()
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
        + "%";

    public Task<Result<BarberSlotContext, Failure>> GetSlotContextAsync(
        Guid barberProfileId,
        Guid? salonId,
        Guid? hairServiceId,
        DateOnly date,
        CancellationToken cancellationToken = default)
        => GetSlotContextCoreAsync(
            barberProfileId,
            salonId,
            hairServiceId,
            date,
            requireVisibleProfile: true,
            cancellationToken);

    public Task<Result<BarberSlotContext, Failure>> GetOwnSlotContextAsync(
        Guid barberProfileId,
        Guid? salonId,
        Guid? hairServiceId,
        DateOnly date,
        CancellationToken cancellationToken = default)
        => GetSlotContextCoreAsync(
            barberProfileId,
            salonId,
            hairServiceId,
            date,
            requireVisibleProfile: false,
            cancellationToken);

    /// <summary>
    /// Общий расчёт контекста слотов; <paramref name="requireVisibleProfile"/> отделяет
    /// публичное чтение от кабинета барбера.
    /// </summary>
    private async Task<Result<BarberSlotContext, Failure>> GetSlotContextCoreAsync(
        Guid barberProfileId,
        Guid? salonId,
        Guid? hairServiceId,
        DateOnly date,
        bool requireVisibleProfile,
        CancellationToken cancellationToken)
    {
        // Профиль читается один раз: видимость для публичного чтения и буфер для сетки.
        // У собственного чтения видимость не проверяется (claim уже подтвердил профиль),
        // но буфер нужен в обоих случаях; отсутствующая строка даёт 0 и дальше упирается
        // в «нет активного салона».
        var profileRow = await Context.BarberProfiles
            .AsNoTracking()
            .Where(profile => profile.Id == barberProfileId)
            .Select(profile => new
            {
                profile.IsActive,
                profile.IsVerified,
                profile.BufferMinutes
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (requireVisibleProfile
            && (profileRow is null || !profileRow.IsActive || !profileRow.IsVerified))
        {
            return NotFound(
                ApiErrorCodes.BarberProfile.SlotsNotFound,
                nameof(BarberProfile),
                barberProfileId);
        }

        var bufferMinutes = profileRow?.BufferMinutes ?? 0;

        // Салон выбирается среди активных: неактивный салон не должен давать слоты.
        var salonLinks = await (
            from link in Context.BarberSalons.AsNoTracking()
            join salon in Context.Salons.AsNoTracking() on link.SalonId equals salon.Id
            where link.BarberProfileId == barberProfileId
                  && salon.IsActive
                  && salon.ModerationStatus == SalonModerationStatus.Active
            select new
            {
                link.Id,
                link.SalonId,
                link.IsPrimary,
                salon.TimeZoneId
            }).ToListAsync(cancellationToken);

        if (salonLinks.Count == 0)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.Common.BarberSlotsSalonNotFound,
                $"The barber profile '{barberProfileId}' has no active salon.",
                barberProfileId));
        }

        var salonLink = salonId is { } requestedSalonId
            ? salonLinks.FirstOrDefault(link => link.SalonId == requestedSalonId)
            : salonLinks
                .OrderByDescending(link => link.IsPrimary)
                .ThenBy(link => link.SalonId)
                .FirstOrDefault();

        if (salonLink is null)
        {
            return new Failure(Error.NotFound(
                ApiErrorCodes.Common.BarberSlotsSalonNotFound,
                $"The barber profile '{barberProfileId}' does not work in salon '{salonId}'.",
                salonId ?? barberProfileId));
        }

        // Исключение на дату важнее недельного шаблона: выходной отменяет обычный день,
        // а свои часы заменяют его границы.
        var dateOverride = await Context.ScheduleOverrides
            .AsNoTracking()
            .Where(entry => entry.BarberSalonId == salonLink.Id && entry.Date == date)
            .Select(entry => new
            {
                entry.IsDayOff,
                entry.StartTime,
                entry.EndTime
            })
            .FirstOrDefaultAsync(cancellationToken);

        var schedule = await Context.WorkingSchedules
            .AsNoTracking()
            .Where(entry => entry.BarberSalonId == salonLink.Id
                            && entry.DayOfWeek == date.DayOfWeek
                            && !entry.IsDayOff)
            .Select(entry => new
            {
                entry.StartTime,
                entry.EndTime
            })
            .FirstOrDefaultAsync(cancellationToken);

        var isWorkingDay = dateOverride is not null
            ? !dateOverride.IsDayOff
            : schedule is not null;
        var startTime = dateOverride?.StartTime ?? schedule?.StartTime ?? default;
        var endTime = dateOverride?.EndTime ?? schedule?.EndTime ?? default;

        // Часы салона — рамка поверх уже посчитанного окна мастера (решение #2). Это
        // единственное место, где считается окно дня, поэтому подрезка здесь автоматически
        // доезжает до сетки слотов и до обеих проверок записи (SlotGrid.Fit/BusyInterval).
        // Ноль строк — «не задано»: салоны, жившие до среза, работают ровно как раньше.
        var salonHours = await BuildSalonHoursQuery(Context, salonLink.SalonId)
            .ToArrayAsync(cancellationToken);

        var frame = SalonHoursFrame.Apply(
            date.DayOfWeek,
            isWorkingDay,
            startTime,
            endTime,
            salonHours);

        switch (frame.Outcome)
        {
            case SalonHoursFrameOutcome.Corrupted:
                LogCorruptedSalonHours(salonLink.SalonId, salonHours.Length);
                break;

            // Семь строк, но нужного дня нет: слоты не блокируем, дырка в справочнике
            // не должна отменять рабочий день мастера, но в логе она обязана остаться.
            case SalonHoursFrameOutcome.DayMissing:
                _logger.LogError(
                    "Salon {SalonId} has no working-hours row for {DayOfWeek}. "
                    + "The salon working-hours frame is ignored for {Date}.",
                    salonLink.SalonId,
                    date.DayOfWeek,
                    date);
                break;
        }

        isWorkingDay = frame.IsWorkingDay;
        startTime = frame.StartTime;
        endTime = frame.EndTime;

        var durationMinutes = Constants.DEFAULT_SLOT_DURATION_MINUTES;
        Guid? barberServiceId = null;
        Guid? requestedHairServiceId = null;

        if (hairServiceId is { } hairServiceFilter)
        {
            // Длительность и идентификатор пары читаются одной строкой: в ответ слотов
            // уходит именно та barber_services, по которой построена сетка (R-20).
            var service = await BuildSlotServiceQuery(
                    Context,
                    barberProfileId,
                    hairServiceFilter)
                .FirstOrDefaultAsync(cancellationToken);

            if (service is null)
            {
                return new Failure(Error.NotFound(
                    ApiErrorCodes.Common.BarberSlotsServiceNotFound,
                    $"The barber profile '{barberProfileId}' does not provide hair service '{hairServiceFilter}'.",
                    hairServiceFilter));
            }

            durationMinutes = service.DurationMinutes;
            barberServiceId = service.BarberServiceId;
            requestedHairServiceId = service.HairServiceId;
        }

        // Окно шире любых реальных смещений UTC (−12..+14): обработчик затем отсекает
        // отпуска по точным границам локального дня.
        var dateStartUtc = new DateTimeOffset(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var windowStart = dateStartUtc.AddDays(-1);
        var windowEnd = dateStartUtc.AddDays(2);

        var timeOffs = await Context.TimeOffs
            .AsNoTracking()
            .Where(timeOff => timeOff.BarberProfileId == barberProfileId
                              && timeOff.StartAt < windowEnd
                              && timeOff.EndAt > windowStart)
            .Select(timeOff => new TimeOffInterval(timeOff.StartAt, timeOff.EndAt))
            .ToListAsync(cancellationToken);

        return new BarberSlotContext(
            barberProfileId,
            salonLink.SalonId,
            salonLink.TimeZoneId,
            date,
            isWorkingDay,
            startTime,
            endTime,
            durationMinutes,
            barberServiceId,
            requestedHairServiceId,
            timeOffs,
            bufferMinutes);
    }

    /// <summary>
    /// Читает часы выбранного салона для рамки слотов одним запросом.
    /// </summary>
    /// <remarks>
    /// Все дни салона приходят одной выборкой по <c>salon_id</c> — уникальный индекс
    /// <c>ux_salon_working_hours_salon_id_day_of_week</c> делает её дешёвой; N+1 нет,
    /// потому что на один расчёт окна читается ровно один салон. Проекция — только четыре
    /// нужных колонки, сущность агрегата целиком не материализуется.
    /// </remarks>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="salonId">Салон, чьи часы читаем.</param>
    /// <returns>Запрос строк часов салона.</returns>
    internal static IQueryable<SalonHoursRow> BuildSalonHoursQuery(
        ApplicationDbContext context,
        Guid salonId)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.SalonWorkingHours
            .AsNoTracking()
            .Where(hours => hours.SalonId == salonId)
            .Select(hours => new SalonHoursRow(
                hours.DayOfWeek,
                hours.IsDayOff,
                hours.StartTime,
                hours.EndTime));
    }

    /// <summary>
    /// Читает часы сразу нескольких салонов одним запросом.
    /// </summary>
    /// <remarks>
    /// Нужен пакетному фильтру доступности: кандидатов в поиске много, и запрос часов
    /// «на салон» дал бы N+1. Уникальный индекс
    /// <c>ux_salon_working_hours_salon_id_day_of_week</c> делает выборку по
    /// <c>salon_id = ANY(…)</c> дешёвой; проекция — только нужные колонки плюс
    /// <see cref="SalonHoursBatchRow.SalonId"/>, чтобы разложить строки по салонам в памяти.
    /// </remarks>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="salonIds">Салоны, чьи часы читаем.</param>
    /// <returns>Запрос строк часов всех перечисленных салонов.</returns>
    internal static IQueryable<SalonHoursBatchRow> BuildSalonHoursBatchQuery(
        ApplicationDbContext context,
        IReadOnlyCollection<Guid> salonIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(salonIds);

        return context.SalonWorkingHours
            .AsNoTracking()
            .Where(hours => salonIds.Contains(hours.SalonId))
            .Select(hours => new SalonHoursBatchRow(
                hours.SalonId,
                hours.DayOfWeek,
                hours.IsDayOff,
                hours.StartTime,
                hours.EndTime));
    }

    /// <summary>
    /// Строка часов салона из пакетного чтения: та же форма, что <see cref="SalonHoursRow"/>,
    /// но с идентификатором салона, чтобы разложить строки по салонам без повторных запросов.
    /// </summary>
    internal sealed record SalonHoursBatchRow(
        Guid SalonId,
        DayOfWeek DayOfWeek,
        bool IsDayOff,
        TimeOnly StartTime,
        TimeOnly EndTime);

    /// <summary>
    /// Пишет <c>LogError</c> о повреждённом наборе часов салона.
    /// </summary>
    /// <remarks>
    /// Решение #1: набор, в котором строк не ноль и не семь, читается как «не задано».
    /// Слоты из-за дырки в справочнике не роняем, но и не молчим.
    /// </remarks>
    private void LogCorruptedSalonHours(Guid salonId, int rowCount)
        => _logger.LogError(
            "Salon {SalonId} has {RowCount} working-hours rows; expected 0 or {ExpectedCount}. "
            + "The salon working hours are read as not set.",
            salonId,
            rowCount,
            Constants.DAYS_IN_WEEK);

    /// <summary>
    /// Строит чтение пары «услуга барбера» по услуге справочника.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>hairServiceId</c> — это <c>hair_services.id</c>, а возвращаемый
    /// <see cref="BarberSlotServiceLookup.BarberServiceId"/> — <c>barber_services.id</c>,
    /// которую принимает создание брони. Оба идентификатора и длительность проецируются
    /// из одной строки, поэтому в ответ слотов уходит та пара, по которой реально
    /// считалась сетка (R-20).
    /// </para>
    /// <para>
    /// У профиля не больше одной строки на услугу справочника: это гарантирует
    /// уникальный индекс <c>ux_barber_services_barber_profile_id_hair_service_id</c>.
    /// Фильтр <c>is_active</c> сохранён: неактивная услуга слотов не даёт.
    /// </para>
    /// </remarks>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="barberProfileId">Профиль, чью услугу читаем.</param>
    /// <param name="hairServiceId">Услуга справочника (<c>hair_services.id</c>).</param>
    /// <returns>Запрос одной пары либо <c>null</c>, если услуга не найдена.</returns>
    internal static IQueryable<BarberSlotServiceLookup> BuildSlotServiceQuery(
        ApplicationDbContext context,
        Guid barberProfileId,
        Guid hairServiceId)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.BarberServices
            .AsNoTracking()
            .Where(service => service.BarberProfileId == barberProfileId
                              && service.HairServiceId == hairServiceId
                              && service.IsActive)
            .Select(service => new BarberSlotServiceLookup(
                service.Id,
                service.HairServiceId,
                service.DurationMinutes));
    }

    public async Task<Result<BarberProfileResponse, Failure>> GetCardByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var profile = await LoadCardProfileAsync(
            id,
            requireVisible: true,
            cancellationToken);

        if (profile is null)
        {
            return NotFound(ApiErrorCodes.BarberProfile.NotFound, nameof(BarberProfile), id);
        }

        var card = await BuildCardAsync(
            profile,
            includeInactiveServices: false,
            includeHiddenPhotos: false,
            cancellationToken);

        return card;
    }

    /// <summary>
    /// Собственная карточка барбера: без фильтра публичной видимости и со скрытыми услугами.
    /// </summary>
    /// <remarks>
    /// Проекция та же, что у публичной карточки (<see cref="BuildCardAsync"/>): контракт
    /// <c>BarberProfileResponse</c> не меняется, а фронтенд переиспользует тип и guard.
    /// Отличие только в предикатах: профиль читается любого статуса (барбер заполняет карточку
    /// до подтверждения), а <c>LoadServicesAsync</c> не режет выключенные строки.
    /// </remarks>
    public async Task<Result<BarberProfileResponse, Failure>> GetOwnCardByIdAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        var profile = await LoadCardProfileAsync(
            barberProfileId,
            requireVisible: false,
            cancellationToken);

        if (profile is null)
        {
            return NotFound(
                ApiErrorCodes.BarberProfile.NotFound,
                nameof(BarberProfile),
                barberProfileId);
        }

        var card = await BuildCardAsync(
            profile,
            includeInactiveServices: true,
            includeHiddenPhotos: true,
            cancellationToken);

        return card;
    }

    /// <summary>
    /// Читает профиль с коллекциями карточки: салоны с расписанием, услуги, специализации
    /// и портфолио.
    /// </summary>
    /// <remarks>
    /// <paramref name="requireVisible"/> — единственное отличие публичного чтения от
    /// собственного: <c>IsActive &amp;&amp; IsVerified</c> против «любой статус».
    /// <c>AsSplitQuery</c> обязателен: четыре коллекции в одном запросе дали бы декартово
    /// произведение. Чтение идёт без отслеживания — карточка только читается.
    /// </remarks>
    private async Task<BarberProfile?> LoadCardProfileAsync(
        Guid id,
        bool requireVisible,
        CancellationToken cancellationToken)
    {
        var query = Context.BarberProfiles
            .AsNoTracking()
            .Include(x => x.Salons)
                .ThenInclude(salon => salon.WorkingSchedules)
            .Include(x => x.Services)
            .Include(x => x.BarberSpecializations)
            .Include(x => x.PortfolioPhotos)
            .AsSplitQuery();

        if (requireVisible)
        {
            query = query.Where(x => x.Id == id && x.IsActive && x.IsVerified);
        }
        else
        {
            query = query.Where(x => x.Id == id);
        }

        return await query.FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Проекция загруженного агрегата в <see cref="BarberProfileResponse"/>.
    /// </summary>
    /// <remarks>
    /// Одна проекция на оба чтения: публичное и собственное. Дублировать восемьдесят строк
    /// ради одного флага нельзя — карточка обязана меняться в одном месте. Флаг
    /// <paramref name="includeInactiveServices"/> уходит в <c>LoadServicesAsync</c>,
    /// <paramref name="includeHiddenPhotos"/> — в фильтр портфолио: публичная карточка
    /// отдаёт только одобренные, опубликованные и не заблокированные кадры
    /// (<c>ModerationStatus == Approved &amp;&amp; IsPublished &amp;&amp; !IsBlocked</c>),
    /// собственная — все фотографии с реальными флагами и статусом, чтобы барбер видел
    /// «На проверке», «Отклонено», «Скрыто» и «Скрыто администратором».
    /// </remarks>
    private async Task<BarberProfileResponse> BuildCardAsync(
        BarberProfile profile,
        bool includeInactiveServices,
        bool includeHiddenPhotos,
        CancellationToken cancellationToken)
    {
        var services = await LoadServicesAsync(
            profile,
            includeInactiveServices,
            cancellationToken);
        var salons = await LoadSalonsAsync(profile, cancellationToken);

        var photos = profile.PortfolioPhotos
            .Where(photo => includeHiddenPhotos
                            || (photo.ModerationStatus == PhotoModerationStatus.Approved
                                && photo.IsPublished
                                && !photo.IsBlocked))
            .OrderBy(photo => photo.SortOrder)
            .ThenBy(photo => photo.CreatedAt)
            .Select(photo => new BarberProfilePhotoResponse(
                photo.Id,
                photo.Url,
                PhotoThumbnails.Of(photo.Url, photo.ThumbnailUrl),
                photo.Description,
                photo.SortOrder,
                photo.IsPublished,
                photo.IsBlocked,
                photo.ModerationStatus,
                photo.RejectionReason))
            .ToList();

        var specializationIds = profile.BarberSpecializations
            .Select(link => link.SpecializationId)
            .Distinct()
            .ToArray();
        var specializationsById = await Context.Specializations
            .AsNoTracking()
            .Where(specialization => specializationIds.Contains(specialization.Id))
            .ToDictionaryAsync(specialization => specialization.Id, cancellationToken);

        var specializations = profile.BarberSpecializations
            .Where(link => specializationsById.ContainsKey(link.SpecializationId))
            .OrderBy(link => specializationsById[link.SpecializationId].Name)
            .Select(link =>
            {
                var specialization = specializationsById[link.SpecializationId];

                return new BarberProfileSpecializationResponse(
                    link.Id,
                    link.SpecializationId,
                    specialization.Name,
                    specialization.Description);
            })
            .ToList();

        // Аватар — это поле другого агрегата (User), поэтому оно читается отдельным узким
        // запросом по первичному ключу. Цена — один индексный lookup `users_pkey` на чтение
        // карточки; отдельного join'а в тяжёлый запрос карточки (четыре Include под
        // AsSplitQuery) нет, и новых индексов не появляется. Пользователь без аватара даёт
        // null, отсутствующая строка (историческая ссылка) — тоже null: карточка не падает.
        // Скрытый администратором кадр маскируется в SQL (CASE), а не в памяти: наружу уходит
        // null, поэтому карточка показывает инициалы.
        var avatarUrl = await BuildCardAvatarQuery(Context, profile.UserId)
            .SingleOrDefaultAsync(cancellationToken);

        return new BarberProfileResponse(
            profile.Id,
            profile.UserId,
            avatarUrl,
            profile.DisplayName.Value,
            profile.Grade,
            profile.Bio,
            profile.YearsOfExperience.Value,
            [.. profile.Languages],
            [.. profile.CertificatesAndTraining],
            profile.Rating,
            profile.ReviewsCount,
            [.. profile.Achievements],
            [.. profile.PaymentMethods],
            [.. profile.CommunicationFormat],
            [.. profile.Goodies],
            profile.LatePolicy,
            profile.IsActive,
            profile.IsVerified,
            services,
            salons,
            specializations,
            [.. profile.AdditionalServices],
            photos,
            profile.BufferMinutes,
            // Рабочий телефон мастера, а не личный телефон владельца: публичная и собственная
            // карточки используют одну проекцию, поэтому поле появляется в обеих.
            profile.PhoneNumber?.Value,
            // Имя Telegram — публичный адрес доставки мастера; ожидающий код и его хеш
            // в карточку не попадают.
            profile.TelegramUsername?.Value,
            profile.IsTelegramUsernameVerified,
            // Имя MAX — публичный адрес доставки мастера; подтверждения владения у него нет.
            profile.MaxUsername?.Value);
    }

    /// <summary>
    /// Строит узкое чтение аватара владельца карточки: только публичный кадр.
    /// </summary>
    /// <remarks>
    /// Один <c>SELECT avatar_url FROM users WHERE id = @id AND NOT is_avatar_blocked
    /// AND avatar_moderation_status = 'Approved'</c> по первичному ключу <c>users_pkey</c>, без join'а.
    /// Скрытый или неодобренный кадр не даёт строки, поэтому <c>SingleOrDefaultAsync</c>
    /// возвращает <c>null</c> — тот же результат, что у прежней <c>CASE</c>-маски, но правило
    /// живёт в одном месте (<see cref="AvatarVisibility.IsPublic"/>). Вынесено в
    /// <c>internal static</c>, чтобы unit-тест проверил трансляцию через <c>ToQueryString()</c>.
    /// </remarks>
    /// <param name="context">Контекст базы.</param>
    /// <param name="userId">Владелец профиля.</param>
    internal static IQueryable<string?> BuildCardAvatarQuery(
        ApplicationDbContext context,
        Guid userId)
    {
        ArgumentNullException.ThrowIfNull(context);

        return AvatarVisibility
            .WherePublic(context.Users.AsNoTracking().Where(user => user.Id == userId))
            .Select(user => user.AvatarUrl);
    }

    /// <summary>
    /// Услуги и салоны собственного профиля для формы ручной записи.
    /// </summary>
    /// <remarks>
    /// В отличие от публичной карточки, профиль не обязан быть активным и подтверждённым:
    /// кабинет доступен и до публикации. Активность самих услуг и салонов сохраняется —
    /// записать клиента на скрытую услугу нельзя. Недельное расписание салона нужно форме,
    /// чтобы показать выходной день; слоты считает отдельный эндпоинт.
    /// </remarks>
    public async Task<Result<BarberBookingOptionsResponse, Failure>> GetBookingOptionsAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        var profile = await Context.BarberProfiles
            .AsNoTracking()
            .Include(x => x.Salons)
                .ThenInclude(salon => salon.WorkingSchedules)
            .Include(x => x.Services)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == barberProfileId, cancellationToken);

        if (profile is null)
        {
            return NotFound(
                ApiErrorCodes.BarberProfile.NotFound,
                nameof(BarberProfile),
                barberProfileId);
        }

        var services = await LoadServicesAsync(
            profile,
            includeInactiveServices: false,
            cancellationToken);
        var salons = await LoadSalonsAsync(profile, cancellationToken);

        return new BarberBookingOptionsResponse(services, salons);
    }

    /// <summary>
    /// Услуги профиля с названием, специализацией и её категорией из справочника.
    /// </summary>
    /// <remarks>
    /// Читает <c>hair_services</c> вместе со <c>specializations</c>: категории у услуги
    /// больше нет, она берётся из категории специализации, а специализация показывается
    /// рядом с категорией в прайсе. Услуги и их цены уже загружены
    /// в агрегат. Услуга, у которой справочник удалён, не показывается — как и в публичной
    /// карточке. <paramref name="includeInactiveServices"/> = <c>false</c> — фильтр публичной
    /// карточки и формы записи: скрытая услуга не показывается клиенту. <c>true</c> —
    /// собственный прайс барбера: скрытая строка остаётся в списке со статусом «Скрыта»,
    /// иначе её нельзя было бы вернуть в работу.
    /// </remarks>
    private async Task<List<BarberProfileServiceResponse>> LoadServicesAsync(
        BarberProfile profile,
        bool includeInactiveServices,
        CancellationToken cancellationToken)
    {
        var hairServiceIds = profile.Services
            .Select(service => service.HairServiceId)
            .Distinct()
            .ToArray();

        // Join, а не два запроса: категория нужна в той же строке, что и услуга.
        var hairServicesById = await (
                from hairService in Context.HairServices.AsNoTracking()
                join specialization in Context.Specializations.AsNoTracking()
                    on hairService.SpecializationId equals specialization.Id
                where hairServiceIds.Contains(hairService.Id)
                select new
                {
                    HairService = hairService,
                    SpecializationId = specialization.Id,
                    SpecializationName = specialization.Name,
                    specialization.Category
                })
            .ToDictionaryAsync(row => row.HairService.Id, cancellationToken);

        return profile.Services
            .Where(service => (includeInactiveServices || service.IsActive)
                              && hairServicesById.ContainsKey(service.HairServiceId))
            .OrderBy(service => hairServicesById[service.HairServiceId].HairService.Name)
            .Select(service =>
            {
                var row = hairServicesById[service.HairServiceId];
                var hairService = row.HairService;

                return new BarberProfileServiceResponse(
                    service.Id,
                    service.HairServiceId,
                    hairService.Name,
                    row.Category,
                    hairService.DefaultDurationMinutes,
                    service.Price,
                    service.DurationMinutes,
                    service.IsActive,
                    row.SpecializationId,
                    row.SpecializationName);
            })
            .ToList();
    }

    /// <summary>
    /// Активные салоны профиля с недельным расписанием пары (барбер, салон).
    /// </summary>
    /// <remarks>
    /// Порядок — основной салон, затем по названию: форма открывается на основном салоне.
    /// Неактивный салон скрыт, даже если связь с барбером осталась.
    /// </remarks>
    private async Task<List<BarberProfileSalonResponse>> LoadSalonsAsync(
        BarberProfile profile,
        CancellationToken cancellationToken)
    {
        var salonIds = profile.Salons.Select(salon => salon.SalonId).Distinct().ToArray();
        var salonsById = await Context.Salons
            .AsNoTracking()
            .Where(salon => salonIds.Contains(salon.Id)
                            && salon.IsActive
                            && salon.ModerationStatus == SalonModerationStatus.Active)
            .ToDictionaryAsync(salon => salon.Id, cancellationToken);

        return profile.Salons
            .Where(link => salonsById.ContainsKey(link.SalonId))
            .OrderByDescending(link => link.IsPrimary)
            .ThenBy(link => salonsById[link.SalonId].Name)
            .Select(link =>
            {
                var salon = salonsById[link.SalonId];

                return new BarberProfileSalonResponse(
                    link.Id,
                    link.SalonId,
                    salon.Name,
                    salon.Address,
                    salon.City,
                    salon.Country,
                    salon.TimeZoneId,
                    salon.Kind,
                    link.IsPrimary,
                    [.. link.WorkingSchedules
                        .OrderBy(schedule => schedule.DayOfWeek)
                        .Select(schedule => new WorkingScheduleResponse(
                            schedule.Id,
                            schedule.DayOfWeek,
                            schedule.StartTime,
                            schedule.EndTime,
                            schedule.IsDayOff))]);
            })
            .ToList();
    }

    public async Task<Result<bool, Failure>> IsOwnedByAsync(
        Guid barberProfileId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var isOwned = await Context.BarberProfiles
            .AsNoTracking()
            .AnyAsync(x => x.Id == barberProfileId && x.UserId == userId, cancellationToken);

        return isOwned;
    }

    public async Task<UnitResult<Failure>> AddAsync(
        BarberProfile barberProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(barberProfile);

        await Context.BarberProfiles.AddAsync(barberProfile, cancellationToken);

        return await SaveChangesAsync(ApiErrorCodes.BarberProfile.AddPrefix, cancellationToken);
    }

    public async Task<UnitResult<Failure>> UpdateAsync(
        BarberProfile barberProfile,
        CancellationToken cancellationToken = default)
        => await SaveGraphAsync(
            barberProfile,
            ApiErrorCodes.BarberProfile.UpdatePrefix,
            cancellationToken);

    public async Task<UnitResult<Failure>> DeleteAsync(
        BarberProfile barberProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(barberProfile);

        Context.BarberProfiles.Remove(barberProfile);

        return await SaveChangesAsync(ApiErrorCodes.BarberProfile.DeletePrefix, cancellationToken);
    }

    /// <summary>
    /// Читает профиль по подготовленному запросу и переводит отсутствие строки в <c>404</c>.
    /// </summary>
    /// <remarks>
    /// Один <c>Include</c> коллекции не требует <c>AsSplitQuery</c>: EF Core выполняет один
    /// SELECT с JOIN, а не семь запросов полного агрегата. Отслеживание включено — вызывающие
    /// меняют профиль и сохраняют его через <c>UpdateAsync</c>, а <c>xmin</c> приходит вместе
    /// с прочитанной строкой.
    /// </remarks>
    private static async Task<Result<BarberProfile, Failure>> GetProfileAsync(
        IQueryable<BarberProfile> query,
        Guid id,
        CancellationToken cancellationToken)
    {
        var profile = await query.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (profile is null)
        {
            return NotFound(ApiErrorCodes.BarberProfile.NotFound, nameof(BarberProfile), id);
        }

        return profile;
    }

    /// <summary>
    /// Плоская строка админской карточки барбера до сборки вложенного чек-листа.
    /// </summary>
    internal sealed record AdminBarberDetailRow(
        Guid Id,
        Guid UserId,
        string DisplayName,
        string Email,
        string? PhoneNumber,
        string? AvatarUrl,
        Grade Grade,
        string? Bio,
        int YearsOfExperience,
        decimal? Rating,
        int ReviewsCount,
        bool IsActive,
        bool IsVerified,
        bool IsEmailVerified,
        int ServicesCount,
        int SalonsCount,
        int ScheduleDaysCount,
        int PhotosCount,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        bool IsAvatarBlocked,
        PhotoModerationStatus AvatarModerationStatus,
        string? AvatarRejectionReason);
}
