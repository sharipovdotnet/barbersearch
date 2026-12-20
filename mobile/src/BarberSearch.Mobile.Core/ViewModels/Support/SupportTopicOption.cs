using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels.Support;

/// <summary>
/// Чип темы обращения: значение для API, подпись и признак выбора.
/// </summary>
/// <remarks>
/// <see cref="IsSelected"/> меняет выбранная тема ViewModel, а разметка показывает состояние
/// чипа без конвертера. Подпись берётся из <see cref="SupportText.Topic"/> при создании;
/// при смене языка Shell пересобирается вместе с ViewModel.
/// </remarks>
public sealed partial class SupportTopicOption : ObservableObject
{
    /// <summary>
    /// Создаёт чип темы.
    /// </summary>
    /// <param name="topic">Тема из контракта API.</param>
    public SupportTopicOption(SupportTopic topic)
    {
        Topic = topic;
        Label = SupportText.Topic(topic);
    }

    /// <summary>
    /// Значение темы для запроса создания обращения.
    /// </summary>
    public SupportTopic Topic { get; }

    /// <summary>
    /// Локализованная подпись чипа.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Подпись для экранного диктора: к выбранному чипу добавляется состояние выбора.
    /// </summary>
    /// <remarks>
    /// Видимая подпись остаётся прежней; состояние «выбрано» озвучивается только здесь.
    /// Строка собирается из текущего языка при каждом чтении, поэтому смена языка,
    /// сопровождаемая пересборкой Shell, даёт правильный текст.
    /// </remarks>
    public string AccessibleLabel => IsSelected
        ? Loc.T("{0}, выбрано", Label)
        : Label;

    /// <summary>
    /// Тема выбрана пользователем.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleLabel))]
    private bool _isSelected;
}
