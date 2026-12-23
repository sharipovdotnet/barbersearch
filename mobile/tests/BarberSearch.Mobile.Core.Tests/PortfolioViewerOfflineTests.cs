using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Domain.Common;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки полноэкранного просмотра для офлайн-медиа: исходник, миниатюра как запасной
/// адрес и пустой кадр, когда показывать нечего.
/// </summary>
/// <remarks>
/// <para>
/// Просмотр получает уже готовые кадры и сам ничего не скачивает: адреса собирает
/// <see cref="BarberPhotoOption.From"/>, а загрузку и запасной кадр ведёт app-контрол
/// <c>CachedImage</c>. Поэтому здесь проверяется только то, какие адреса попадут в его
/// привязки, и что просмотр не меняет выбор кадров и счётчики.
/// </para>
/// <para>
/// Сеть и медиа-кэш в этих тестах не нужны: Core не обращается к ним, поэтому отсутствие
/// кэша не может уронить просмотр. Пустой список кадров тоже безопасен: просмотр остаётся
/// в пустом состоянии. Случай, когда у кадра нет ни исходника, ни миниатюры, разбирает
/// <c>CachedImage</c>: он оставляет пустой кадр вместо чужого или предыдущего.
/// </para>
/// </remarks>
public sealed class PortfolioViewerOfflineTests
{
    private static readonly Uri BaseAddress = new("http://localhost:5243/");

    [Fact]
    public void Initialize_CurrentPhotoWithThumbnail_ShowsOriginalAndThumbnailFallback()
    {
        var viewModel = new PortfolioViewerViewModel();

        viewModel.Initialize(
            [
                Photo(
                    "/api/media/portfolio/first.webp",
                    "/api/media/portfolio/first-thumb.webp",
                    "Первая"),
                Photo(
                    "/api/media/portfolio/second.webp",
                    "/api/media/portfolio/second-thumb.webp",
                    "Вторая"),
            ],
            index: 1);

        var current = viewModel.Photos[viewModel.Position];

        // Полный кадр — исходник; миниатюра нужна только как запасной адрес.
        Assert.Equal(1, viewModel.Position);
        Assert.Equal("http://localhost:5243/api/media/portfolio/second.webp", current.ImageUrl);
        Assert.Equal("http://localhost:5243/api/media/portfolio/second-thumb.webp", current.TileImageUrl);
    }

    [Fact]
    public void Initialize_ThumbnailMissing_UsesMdVariantAsFallback()
    {
        var viewModel = new PortfolioViewerViewModel();

        viewModel.Initialize(
            [Photo("/api/media/portfolio/photo.webp")],
            index: 0);

        var current = Assert.Single(viewModel.Photos);

        // Своя раздача без готовой миниатюры: запасным адресом становится вариант md,
        // а не исходник повторно.
        Assert.Equal("http://localhost:5243/api/media/portfolio/photo.webp", current.ImageUrl);
        Assert.Equal(
            "http://localhost:5243/api/media/portfolio/photo.webp?size=md",
            current.TileImageUrl);
    }

    [Fact]
    public void Initialize_ExternalPhotoWithoutThumbnail_FallbackEqualsOriginal()
    {
        var viewModel = new PortfolioViewerViewModel();

        viewModel.Initialize(
            [Photo("https://cdn.example.test/portfolio/legacy.webp")],
            index: 0);

        var current = Assert.Single(viewModel.Photos);

        // У внешней легаси-ссылки миниатюры нет: запасной адрес совпадает с исходником.
        // CachedImage не запрашивает тот же URL второй раз и при офлайн-промахе оставляет
        // пустой кадр, а не чужой или предыдущий.
        Assert.Equal("https://cdn.example.test/portfolio/legacy.webp", current.ImageUrl);
        Assert.Equal(current.ImageUrl, current.TileImageUrl);
    }

    [Fact]
    public void Initialize_NoPhotos_EmptyFrameDoesNotThrow()
    {
        var viewModel = new PortfolioViewerViewModel();

        var exception = Record.Exception(() => viewModel.Initialize([], index: 5));

        // Кадров нет — счётчик, подпись и видимость подписи остаются согласованными,
        // и обращение к кэшу не требуется.
        Assert.Null(exception);
        Assert.Empty(viewModel.Photos);
        Assert.Equal(0, viewModel.Position);
        Assert.Equal("0 из 0", viewModel.CounterText);
        Assert.Equal(string.Empty, viewModel.CaptionText);
        Assert.False(viewModel.HasCaption);
    }

    [Fact]
    public void Position_Changed_KeepsPhotosAndUpdatesCounterAndCurrentUrls()
    {
        var viewModel = new PortfolioViewerViewModel();

        viewModel.Initialize(
            [
                Photo("/api/media/portfolio/one.webp", description: "Первая"),
                Photo("/api/media/portfolio/two.webp", description: "Вторая"),
                Photo("/api/media/portfolio/three.webp", description: "Третья"),
            ],
            index: 0);

        viewModel.Position = 2;

        // Листание меняет только текущий номер: список кадров и их порядок не пересобираются.
        Assert.Equal(3, viewModel.Photos.Count);
        Assert.Equal("Первая", viewModel.Photos[0].Description);
        Assert.Equal("Вторая", viewModel.Photos[1].Description);
        Assert.Equal("Третья", viewModel.Photos[2].Description);
        Assert.Equal("3 из 3", viewModel.CounterText);
        Assert.Equal("Третья", viewModel.CaptionText);
        var current = viewModel.Photos[viewModel.Position];
        Assert.Equal(
            "http://localhost:5243/api/media/portfolio/three.webp",
            current.ImageUrl);
        Assert.Equal(
            "http://localhost:5243/api/media/portfolio/three.webp?size=md",
            current.TileImageUrl);
    }

    [Fact]
    public void Position_Changed_RaisesCounterAndCaptionNotifications()
    {
        var viewModel = new PortfolioViewerViewModel();
        viewModel.Initialize(
            [Photo("/api/media/portfolio/one.webp"), Photo("/api/media/portfolio/two.webp")],
            index: 0);

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        viewModel.Position = 1;

        // Двусторонняя привязка CarouselView должна обновить счётчик и подпись без
        // дополнительной перезагрузки страницы.
        Assert.Contains(nameof(PortfolioViewerViewModel.CounterText), changed);
        Assert.Contains(nameof(PortfolioViewerViewModel.CaptionText), changed);
        Assert.Contains(nameof(PortfolioViewerViewModel.HasCaption), changed);
    }

    private static BarberPhotoOption Photo(
        string url,
        string? thumbnailUrl = null,
        string? description = null) =>
        BarberPhotoOption.From(
            new BarberProfilePhotoResponse(
                Guid.CreateVersion7(),
                url,
                ThumbnailUrl: thumbnailUrl,
                description,
                SortOrder: 0,
                IsPublished: true,
                IsBlocked: false,
                PhotoModerationStatus.Approved,
                RejectionReason: null),
            BaseAddress,
            "Тимур Мастеров",
            number: 1);
}
