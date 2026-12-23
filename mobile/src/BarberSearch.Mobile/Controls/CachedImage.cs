using System.Reflection;
using BarberSearch.Mobile.Core.Media;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Изображение из локального медиа-кэша с запасным адресом и подписью-заглушкой.
/// </summary>
/// <remarks>
/// <para>
/// Основной путь — <see cref="IMediaCache"/>: файл из приватной кэш-папки показывается
/// через <see cref="ImageSource.FromFile(string)"/>, без <c>UriImageSource</c>. Если сервис
/// недоступен (дизайнер или тесты), контрол ведёт себя как прежний <see cref="Image"/> с
/// прямым URI, чтобы разметка не оставалась пустой.
/// </para>
/// <para>
/// При смене адреса предыдущая загрузка отменяется вместе с поколением: переиспользованный
/// шаблон <c>CollectionView</c>/<c>CarouselView</c> не показывает чужой кадр. Если файл не
/// открылся платформой и она сообщает об этом свойством <c>IsLoadingFailed</c>, запись кэша
/// инвалидируется и один раз пробуется запасной адрес; затем показывается текстовая
/// заглушка или пустой кадр. В MAUI 10.0.0 такого свойства у <see cref="Image"/> нет,
/// поэтому основной защитой от битого файла остаётся проверка сигнатуры и размера в
/// <see cref="IMediaCache"/>; проверка свойства оставлена через рефлексию на будущие версии.
/// </para>
/// </remarks>
public sealed class CachedImage : ContentView, IDisposable
{
    /// <summary>
    /// Необязательное свойство платформы о неудачной загрузке: в MAUI 10.0.0 его нет, но
    /// проверка через рефлексию позволяет не зависеть от конкретной версии.
    /// </summary>
    private static readonly PropertyInfo? LoadingFailedProperty =
        typeof(Image).GetProperty("IsLoadingFailed", BindingFlags.Public | BindingFlags.Instance);

    /// <summary>
    /// Биндинг-свойство <see cref="SourceUrl"/>.
    /// </summary>
    public static readonly BindableProperty SourceUrlProperty = BindableProperty.Create(
        nameof(SourceUrl),
        typeof(string),
        typeof(CachedImage),
        null,
        propertyChanged: OnSourceChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="FallbackSourceUrl"/>.
    /// </summary>
    public static readonly BindableProperty FallbackSourceUrlProperty = BindableProperty.Create(
        nameof(FallbackSourceUrl),
        typeof(string),
        typeof(CachedImage),
        null,
        propertyChanged: OnSourceChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="FallbackText"/>.
    /// </summary>
    public static readonly BindableProperty FallbackTextProperty = BindableProperty.Create(
        nameof(FallbackText),
        typeof(string),
        typeof(CachedImage),
        string.Empty,
        propertyChanged: OnFallbackTextChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="Aspect"/>.
    /// </summary>
    public static readonly BindableProperty AspectProperty = BindableProperty.Create(
        nameof(Aspect),
        typeof(Microsoft.Maui.Aspect),
        typeof(CachedImage),
        Microsoft.Maui.Aspect.AspectFill,
        propertyChanged: OnAspectChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="FallbackFontFamily"/>.
    /// </summary>
    public static readonly BindableProperty FallbackFontFamilyProperty = BindableProperty.Create(
        nameof(FallbackFontFamily),
        typeof(string),
        typeof(CachedImage),
        "GeistSemiBold",
        propertyChanged: OnFallbackFontChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="FallbackFontSize"/>.
    /// </summary>
    public static readonly BindableProperty FallbackFontSizeProperty = BindableProperty.Create(
        nameof(FallbackFontSize),
        typeof(double),
        typeof(CachedImage),
        22d,
        propertyChanged: OnFallbackFontChanged);

    private readonly Image _image = new()
    {
        Aspect = Microsoft.Maui.Aspect.AspectFill,
        HorizontalOptions = LayoutOptions.Fill,
        VerticalOptions = LayoutOptions.Fill,
    };

    private readonly Label _fallbackLabel = new()
    {
        FontFamily = "GeistSemiBold",
        FontSize = 22,
        HorizontalOptions = LayoutOptions.Center,
        HorizontalTextAlignment = TextAlignment.Center,
        VerticalOptions = LayoutOptions.Center,
        VerticalTextAlignment = TextAlignment.Center,
    };

    private CancellationTokenSource? _loadCancellation;
    private int _generation;
    private string? _currentUrl;
    private bool _currentIsFallback;
    private bool _failureHandled;

    /// <summary>
    /// Создаёт контрол.
    /// </summary>
    public CachedImage()
    {
        var grid = new Grid();
        grid.Children.Add(_image);
        grid.Children.Add(_fallbackLabel);

        Content = grid;
        _image.PropertyChanged += OnImagePropertyChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Основной адрес изображения.
    /// </summary>
    public string? SourceUrl
    {
        get => (string?)GetValue(SourceUrlProperty);
        set => SetValue(SourceUrlProperty, value);
    }

    /// <summary>
    /// Запасной адрес (например, миниатюра для полноэкранного просмотра).
    /// </summary>
    public string? FallbackSourceUrl
    {
        get => (string?)GetValue(FallbackSourceUrlProperty);
        set => SetValue(FallbackSourceUrlProperty, value);
    }

    /// <summary>
    /// Текст, который показывается, когда картинки нет (например, инициалы мастера).
    /// </summary>
    public string FallbackText
    {
        get => (string?)GetValue(FallbackTextProperty) ?? string.Empty;
        set => SetValue(FallbackTextProperty, value);
    }

    /// <summary>
    /// Режим вписывания изображения; по умолчанию <see cref="Aspect.AspectFill"/>.
    /// </summary>
    public Microsoft.Maui.Aspect Aspect
    {
        get => (Microsoft.Maui.Aspect)GetValue(AspectProperty);
        set => SetValue(AspectProperty, value);
    }

    /// <summary>
    /// Шрифт текста-заглушки; по умолчанию существующий GeistSemiBold.
    /// </summary>
    public string FallbackFontFamily
    {
        get => (string)GetValue(FallbackFontFamilyProperty);
        set => SetValue(FallbackFontFamilyProperty, value);
    }

    /// <summary>
    /// Размер текста-заглушки; по умолчанию 22, как у инициалов аватара.
    /// </summary>
    public double FallbackFontSize
    {
        get => (double)GetValue(FallbackFontSizeProperty);
        set => SetValue(FallbackFontSizeProperty, value);
    }

    /// <summary>
    /// Освобождает текущую загрузку и подписки контрола.
    /// </summary>
    public void Dispose()
    {
        CancelAndClear();
        _image.PropertyChanged -= OnImagePropertyChanged;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Отменяет текущую загрузку и начинает новую для выбранного адреса.
    /// </summary>
    private void Restart()
    {
        CancelPending();
        _generation++;

        var generation = _generation;
        _image.Source = null;
        _fallbackLabel.IsVisible = false;
        _currentUrl = null;
        _currentIsFallback = false;
        _failureHandled = false;

        _loadCancellation = new CancellationTokenSource();
        _ = LoadAsync(generation, _loadCancellation.Token);
    }

    /// <summary>
    /// Загружает основной адрес, затем запасной, затем показывает заглушку.
    /// </summary>
    /// <param name="generation">Поколение загрузки.</param>
    /// <param name="ct">Токен отмены.</param>
    private async Task LoadAsync(int generation, CancellationToken ct)
    {
        try
        {
            var sourceUrl = NormalizeUrl(SourceUrl);
            var fallbackUrl = NormalizeUrl(FallbackSourceUrl);

            if (sourceUrl is null && fallbackUrl is null)
            {
                ShowFallbackText();

                return;
            }

            var cache = ResolveCache();

            if (cache is null)
            {
                if (generation == _generation)
                {
                    ShowDirectUri(sourceUrl ?? fallbackUrl!, sourceUrl is null);
                }

                return;
            }

            if (sourceUrl is not null)
            {
                var entry = await cache.GetAsync(sourceUrl, ct);

                if (ct.IsCancellationRequested || generation != _generation)
                {
                    return;
                }

                if (entry is not null)
                {
                    ShowLocalFile(entry.LocalPath, sourceUrl, isFallback: false);

                    return;
                }
            }

            if (fallbackUrl is not null
                && !string.Equals(fallbackUrl, sourceUrl, StringComparison.Ordinal))
            {
                var entry = await cache.GetAsync(fallbackUrl, ct);

                if (ct.IsCancellationRequested || generation != _generation)
                {
                    return;
                }

                if (entry is not null)
                {
                    ShowLocalFile(entry.LocalPath, fallbackUrl, isFallback: true);

                    return;
                }
            }

            if (generation == _generation)
            {
                ShowFallbackText();
            }
        }
        catch (OperationCanceledException)
        {
            // Источник сменился или контрол ушёл с экрана: новый запуск уже всё очистил.
        }
        catch (Exception)
        {
            if (generation == _generation)
            {
                ShowFallbackText();
            }
        }
    }

    /// <summary>
    /// Показывает локальный файл кэша и запоминает, какой адрес сейчас на экране.
    /// </summary>
    private void ShowLocalFile(string localPath, string url, bool isFallback)
    {
        _image.Source = ImageSource.FromFile(localPath);
        _fallbackLabel.IsVisible = false;
        _currentUrl = url;
        _currentIsFallback = isFallback;
        _failureHandled = false;
    }

    /// <summary>
    /// Показывает прямой URI, когда контейнер сервисов недоступен.
    /// </summary>
    private void ShowDirectUri(string url, bool isFallback)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            ShowFallbackText();

            return;
        }

        _image.Source = ImageSource.FromUri(uri);
        _fallbackLabel.IsVisible = false;
        _currentUrl = url;
        _currentIsFallback = isFallback;
        _failureHandled = false;
    }

    /// <summary>
    /// Показывает текстовую заглушку или пустой кадр, если текста нет.
    /// </summary>
    private void ShowFallbackText()
    {
        _image.Source = null;
        _fallbackLabel.Text = FallbackText;
        _fallbackLabel.IsVisible = !string.IsNullOrEmpty(FallbackText);
        _currentUrl = null;
        _currentIsFallback = false;
        _failureHandled = false;
    }

    /// <summary>
    /// Реагирует на неудачную загрузку файла платформой.
    /// </summary>
    private void OnImagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (LoadingFailedProperty is null)
        {
            return;
        }

        if (!string.Equals(
                e.PropertyName,
                LoadingFailedProperty.Name,
                StringComparison.Ordinal)
            || LoadingFailedProperty.GetValue(_image) is not true
            || _image.Source is null
            || _failureHandled)
        {
            return;
        }

        var currentUrl = _currentUrl;

        if (currentUrl is null)
        {
            return;
        }

        _failureHandled = true;
        _ = HandleImageFailureAsync(_generation, currentUrl, _currentIsFallback);
    }

    /// <summary>
    /// Инвалидирует неоткрывшийся файл и один раз пробует запасной адрес.
    /// </summary>
    private async Task HandleImageFailureAsync(int generation, string url, bool isFallback)
    {
        try
        {
            var cache = ResolveCache();

            if (cache is not null)
            {
                try
                {
                    await cache.InvalidateAsync(url);
                }
                catch (Exception)
                {
                    // Инвалидация — подсказка; следующий онлайн-запрос всё равно обновит файл.
                }
            }

            if (generation != _generation)
            {
                return;
            }

            var fallbackUrl = NormalizeUrl(FallbackSourceUrl);

            if (!isFallback
                && fallbackUrl is not null
                && !string.Equals(fallbackUrl, url, StringComparison.Ordinal))
            {
                if (cache is not null)
                {
                    var entry = await cache.GetAsync(fallbackUrl);

                    if (generation != _generation)
                    {
                        return;
                    }

                    if (entry is not null)
                    {
                        ShowLocalFile(entry.LocalPath, fallbackUrl, isFallback: true);

                        return;
                    }
                }
                else
                {
                    ShowDirectUri(fallbackUrl, isFallback: true);

                    return;
                }
            }

            if (generation == _generation)
            {
                ShowFallbackText();
            }
        }
        catch (OperationCanceledException)
        {
            // Контрол уже переключился на другой источник.
        }
        catch (Exception)
        {
            if (generation == _generation)
            {
                ShowFallbackText();
            }
        }
    }

    /// <summary>
    /// Получает кэш из контейнера приложения или обработчика контрола.
    /// </summary>
    private IMediaCache? ResolveCache()
    {
        try
        {
            var services = Handler?.MauiContext?.Services
                ?? IPlatformApplication.Current?.Services;

            return services?.GetService(typeof(IMediaCache)) as IMediaCache;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Отменяет текущую загрузку и очищает кадр при уходе с экрана.
    /// </summary>
    private void CancelAndClear()
    {
        _generation++;
        CancelPending();
        _image.Source = null;
        _fallbackLabel.IsVisible = false;
        _currentUrl = null;
        _currentIsFallback = false;
        _failureHandled = false;
    }

    /// <summary>
    /// Освобождает предыдущий токен отмены.
    /// </summary>
    private void CancelPending()
    {
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
    }

    /// <summary>
    /// Проверяет абсолютный <c>http(s)</c>-адрес.
    /// </summary>
    private static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? trimmed
            : null;
    }

    private void OnLoaded(object? sender, EventArgs e) => Restart();

    private void OnUnloaded(object? sender, EventArgs e) => CancelAndClear();

    private static void OnSourceChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((CachedImage)bindable).Restart();

    private static void OnFallbackTextChanged(
        BindableObject bindable,
        object oldValue,
        object newValue)
    {
        var control = (CachedImage)bindable;
        control._fallbackLabel.Text = control.FallbackText;

        if (control._image.Source is null && control._currentUrl is null)
        {
            control._fallbackLabel.IsVisible = !string.IsNullOrEmpty(control.FallbackText);
        }
    }

    private static void OnAspectChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((CachedImage)bindable)._image.Aspect = (Microsoft.Maui.Aspect)newValue;

    private static void OnFallbackFontChanged(
        BindableObject bindable,
        object oldValue,
        object newValue)
    {
        var control = (CachedImage)bindable;
        control._fallbackLabel.FontFamily = control.FallbackFontFamily;
        control._fallbackLabel.FontSize = control.FallbackFontSize;
    }
}
