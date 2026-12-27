using Microsoft.Maui.Graphics;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Кольцевая диаграмма денежной сводки дня: нейтральная дорожка и три сегмента —
/// «Сделано», «Осталось» и «Отмена».
/// </summary>
/// <remarks>
/// <para>
/// Контрол рисует только кольцо; сумму дня в центр ставит разметка. Доли приходят из
/// ViewModel денежными пропорциями (0..1), поэтому координаты и углы считаются здесь,
/// а не в XAML. Цвета — семантические токены, переданные через <see cref="AppThemeBinding"/>:
/// при смене темы меняется свойство-цвет, и кольцо перерисовывается.
/// </para>
/// <para>
/// Кольцо декоративно: оно не принимает касания и исключено из дерева доступности в
/// разметке, поэтому диктор читает легенду и сумму в центре, а не пустой холст.
/// </para>
/// </remarks>
public sealed class DayDonutView : GraphicsView
{
    /// <summary>
    /// Биндинг-свойство <see cref="DoneShare"/>.
    /// </summary>
    public static readonly BindableProperty DoneShareProperty = BindableProperty.Create(
        nameof(DoneShare),
        typeof(double),
        typeof(DayDonutView),
        0d,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="RemainingShare"/>.
    /// </summary>
    public static readonly BindableProperty RemainingShareProperty = BindableProperty.Create(
        nameof(RemainingShare),
        typeof(double),
        typeof(DayDonutView),
        0d,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="CancelledShare"/>.
    /// </summary>
    public static readonly BindableProperty CancelledShareProperty = BindableProperty.Create(
        nameof(CancelledShare),
        typeof(double),
        typeof(DayDonutView),
        0d,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="DoneColor"/>.
    /// </summary>
    public static readonly BindableProperty DoneColorProperty = BindableProperty.Create(
        nameof(DoneColor),
        typeof(Color),
        typeof(DayDonutView),
        Colors.Transparent,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="RemainingColor"/>.
    /// </summary>
    public static readonly BindableProperty RemainingColorProperty = BindableProperty.Create(
        nameof(RemainingColor),
        typeof(Color),
        typeof(DayDonutView),
        Colors.Transparent,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="CancelledColor"/>.
    /// </summary>
    public static readonly BindableProperty CancelledColorProperty = BindableProperty.Create(
        nameof(CancelledColor),
        typeof(Color),
        typeof(DayDonutView),
        Colors.Transparent,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Биндинг-свойство <see cref="TrackColor"/>.
    /// </summary>
    public static readonly BindableProperty TrackColorProperty = BindableProperty.Create(
        nameof(TrackColor),
        typeof(Color),
        typeof(DayDonutView),
        Colors.Transparent,
        propertyChanged: OnVisualChanged);

    /// <summary>
    /// Создаёт кольцо и подключает рисовальщик.
    /// </summary>
    public DayDonutView()
    {
        Drawable = new DayDonutDrawable(this);
        BackgroundColor = Colors.Transparent;
        InputTransparent = true;
    }

    /// <summary>
    /// Денежная доля «Сделано»: 0..1.
    /// </summary>
    public double DoneShare
    {
        get => (double)GetValue(DoneShareProperty);
        set => SetValue(DoneShareProperty, value);
    }

    /// <summary>
    /// Денежная доля «Осталось»: 0..1.
    /// </summary>
    public double RemainingShare
    {
        get => (double)GetValue(RemainingShareProperty);
        set => SetValue(RemainingShareProperty, value);
    }

    /// <summary>
    /// Денежная доля «Отмена»: 0..1.
    /// </summary>
    public double CancelledShare
    {
        get => (double)GetValue(CancelledShareProperty);
        set => SetValue(CancelledShareProperty, value);
    }

    /// <summary>
    /// Цвет сегмента «Сделано».
    /// </summary>
    public Color DoneColor
    {
        get => (Color)GetValue(DoneColorProperty);
        set => SetValue(DoneColorProperty, value);
    }

    /// <summary>
    /// Цвет сегмента «Осталось».
    /// </summary>
    public Color RemainingColor
    {
        get => (Color)GetValue(RemainingColorProperty);
        set => SetValue(RemainingColorProperty, value);
    }

    /// <summary>
    /// Цвет сегмента «Отмена».
    /// </summary>
    public Color CancelledColor
    {
        get => (Color)GetValue(CancelledColorProperty);
        set => SetValue(CancelledColorProperty, value);
    }

    /// <summary>
    /// Цвет нейтральной дорожки кольца.
    /// </summary>
    public Color TrackColor
    {
        get => (Color)GetValue(TrackColorProperty);
        set => SetValue(TrackColorProperty, value);
    }

    /// <summary>
    /// Перерисовывает кольцо после смены доли или цвета (в том числе после смены темы).
    /// </summary>
    private static void OnVisualChanged(
        BindableObject bindable,
        object oldValue,
        object newValue) =>
        ((DayDonutView)bindable).Invalidate();

    /// <summary>
    /// Рисует дорожку и сегменты кольца по текущим свойствам контрола.
    /// </summary>
    private sealed class DayDonutDrawable : IDrawable
    {
        /// <summary>
        /// Шаг ломаной сегмента в градусах: 2° на кольце 112 pt дают незаметную
        /// погрешность хорды, но не зависят от платформенного рисования дуг.
        /// </summary>
        private const float SegmentStepDegrees = 2f;

        private readonly DayDonutView _view;

        /// <summary>
        /// Создаёт рисовальщик для кольца.
        /// </summary>
        /// <param name="view">Контрол, чьи доли и цвета он рисует.</param>
        public DayDonutDrawable(DayDonutView view) => _view = view;

        /// <inheritdoc />
        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            var side = MathF.Min(dirtyRect.Width, dirtyRect.Height);
            var strokeWidth = side * 0.14f;
            var radius = (side / 2f) - (strokeWidth / 2f) - 1f;

            if (side <= 0f || strokeWidth <= 0f || radius <= 0f)
            {
                return;
            }

            var centerX = dirtyRect.X + (dirtyRect.Width / 2f);
            var centerY = dirtyRect.Y + (dirtyRect.Height / 2f);
            var shares = Shares();

            canvas.SaveState();
            canvas.StrokeSize = strokeWidth;
            canvas.StrokeLineCap = LineCap.Butt;
            canvas.StrokeLineJoin = LineJoin.Round;
            canvas.StrokeColor = _view.TrackColor;
            canvas.DrawCircle(centerX, centerY, radius);

            if (shares.Total > 0d)
            {
                DrawSegments(canvas, shares, centerX, centerY, radius);
            }

            canvas.RestoreState();
        }

        /// <summary>
        /// Рисует сегменты по кругу. Каждый сегмент — обведённая ломаная из явно
        /// вычисленных точек на окружности, а не <c>ICanvas.DrawArc</c>: на Android
        /// последний рисовал дополнение дуги и перекрывал предыдущие сегменты, из-за
        /// чего кольцо почти целиком окрашивалось в цвет последнего показателя.
        /// Угол 0 — правая точка кольца, положительные углы идут по часовой стрелке
        /// (ось Y направлена вниз), поэтому отсчёт начинается с верха (-90°).
        /// Единственный ненулевой сегмент — полное кольцо через <c>DrawCircle</c>:
        /// ломаная на 360° замкнулась бы без видимого разрыва и без нужды в дугах.
        /// Очень маленькие доли остаются сегментами без минимального угла: диаграмма
        /// не должна преувеличивать их вклад.
        /// </summary>
        private void DrawSegments(
            ICanvas canvas,
            (double Done, double Remaining, double Cancelled, double Total) shares,
            float centerX,
            float centerY,
            float radius)
        {
            var segments = new List<(double Share, Color Color)>(3);

            if (shares.Done > 0d)
            {
                segments.Add((shares.Done, _view.DoneColor));
            }

            if (shares.Remaining > 0d)
            {
                segments.Add((shares.Remaining, _view.RemainingColor));
            }

            if (shares.Cancelled > 0d)
            {
                segments.Add((shares.Cancelled, _view.CancelledColor));
            }

            if (segments.Count == 1)
            {
                canvas.StrokeColor = segments[0].Color;
                canvas.DrawCircle(centerX, centerY, radius);

                return;
            }

            var startAngle = -90f;

            foreach (var segment in segments)
            {
                var sweep = (float)(segment.Share * 360d);

                DrawSegment(
                    canvas,
                    segment.Color,
                    centerX,
                    centerY,
                    radius,
                    startAngle,
                    sweep);
                startAngle += sweep;
            }
        }

        /// <summary>
        /// Обводит один сегмент кольца ломаной от начального угла на заданный размах.
        /// </summary>
        /// <param name="canvas">Полотно кольца.</param>
        /// <param name="color">Цвет сегмента.</param>
        /// <param name="centerX">Центр кольца по X.</param>
        /// <param name="centerY">Центр кольца по Y.</param>
        /// <param name="radius">Радиус осевой линии кольца.</param>
        /// <param name="startAngle">Начальный угол в градусах от правой точки.</param>
        /// <param name="sweep">Размах по часовой стрелке в градусах; больше нуля.</param>
        private static void DrawSegment(
            ICanvas canvas,
            Color color,
            float centerX,
            float centerY,
            float radius,
            float startAngle,
            float sweep)
        {
            if (sweep <= 0f)
            {
                return;
            }

            var steps = Math.Max(1, (int)MathF.Ceiling(sweep / SegmentStepDegrees));
            var path = new PathF();

            path.MoveTo(
                centerX + (radius * PointCos(startAngle)),
                centerY + (radius * PointSin(startAngle)));

            for (var step = 1; step <= steps; step++)
            {
                var angle = startAngle + (sweep * step / steps);

                path.LineTo(
                    centerX + (radius * PointCos(angle)),
                    centerY + (radius * PointSin(angle)));
            }

            canvas.StrokeColor = color;
            canvas.DrawPath(path);
        }

        /// <summary>
        /// Косинус угла в градусах для точки на окружности.
        /// </summary>
        private static float PointCos(float degrees) =>
            MathF.Cos(degrees * MathF.PI / 180f);

        /// <summary>
        /// Синус угла в градусах для точки на окружности.
        /// </summary>
        private static float PointSin(float degrees) =>
            MathF.Sin(degrees * MathF.PI / 180f);

        /// <summary>
        /// Приводит доли к безопасным неотрицательным значениям и нормализует их сумму.
        /// </summary>
        private (double Done, double Remaining, double Cancelled, double Total) Shares()
        {
            var done = Sanitize(_view.DoneShare);
            var remaining = Sanitize(_view.RemainingShare);
            var cancelled = Sanitize(_view.CancelledShare);
            var total = done + remaining + cancelled;

            return total > 0d
                ? (done / total, remaining / total, cancelled / total, total)
                : (0d, 0d, 0d, 0d);
        }

        /// <summary>
        /// Отбрасывает отрицательные и нечисловые доли.
        /// </summary>
        private static double Sanitize(double share) =>
            double.IsFinite(share) && share > 0d ? share : 0d;
    }
}
