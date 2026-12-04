using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит настройки быстрого входа в <see cref="Preferences"/> одной JSON-строкой.
/// </summary>
/// <remarks>
/// Ключ <c>barbersearch.quicksignin</c> лежит рядом с языком и темой: это такая же настройка
/// устройства, а не секрет — токенов и ключа здесь нет. Повреждённая запись считается
/// настройками по умолчанию: приложение не должно падать из-за неё на старте.
/// </remarks>
public sealed class PreferencesQuickSignInSettingsStore : IQuickSignInSettingsStore
{
    /// <summary>
    /// Ключ настройки в <c>Preferences</c>.
    /// </summary>
    private const string StorageKey = "barbersearch.quicksignin";

    /// <inheritdoc />
    public QuickSignInSettings Read()
    {
        string raw;

        try
        {
            raw = Preferences.Default.Get(StorageKey, string.Empty);
        }
        catch (Exception)
        {
            return new QuickSignInSettings();
        }

        if (string.IsNullOrEmpty(raw))
        {
            return new QuickSignInSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<QuickSignInSettings>(raw, ApiJson.Options)
                ?? new QuickSignInSettings();
        }
        catch (JsonException)
        {
            // Запись сделана другой версией приложения и не разбирается — считаем «как есть».
            Preferences.Default.Remove(StorageKey);

            return new QuickSignInSettings();
        }
    }

    /// <inheritdoc />
    public void Write(QuickSignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(settings, ApiJson.Options));
        }
        catch (Exception)
        {
            // Сбой настройки не должен ронять экран: значение вернётся к прежнему при следующем
            // чтении, а пара уже живёт в памяти.
        }
    }
}
