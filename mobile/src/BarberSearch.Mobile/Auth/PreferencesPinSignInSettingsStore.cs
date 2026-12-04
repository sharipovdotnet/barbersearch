using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит настройки входа по 4-значному коду в <see cref="Preferences"/> одной JSON-строкой.
/// </summary>
/// <remarks>
/// Ключ <c>barbersearch.pinsignin</c> лежит рядом с языком, темой и настройками биометрии: это
/// такая же настройка устройства, а не секрет — ни кода, ни его хеша здесь нет. Отдельный ключ,
/// а не поля в <c>barbersearch.quicksignin</c>: у режимов разные жизненные циклы, и один
/// сломанный JSON не должен выключать второй способ входа. Повреждённая запись считается
/// настройками по умолчанию — приложение не должно падать из-за неё на старте.
/// </remarks>
public sealed class PreferencesPinSignInSettingsStore : IPinSignInSettingsStore
{
    /// <summary>
    /// Ключ настройки в <c>Preferences</c>.
    /// </summary>
    private const string StorageKey = "barbersearch.pinsignin";

    /// <inheritdoc />
    public PinSignInSettings Read()
    {
        string raw;

        try
        {
            raw = Preferences.Default.Get(StorageKey, string.Empty);
        }
        catch (Exception)
        {
            return new PinSignInSettings();
        }

        if (string.IsNullOrEmpty(raw))
        {
            return new PinSignInSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<PinSignInSettings>(raw, ApiJson.Options)
                ?? new PinSignInSettings();
        }
        catch (JsonException)
        {
            // Запись сделана другой версией приложения и не разбирается — считаем «как есть».
            Preferences.Default.Remove(StorageKey);

            return new PinSignInSettings();
        }
    }

    /// <inheritdoc />
    public void Write(PinSignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(settings, ApiJson.Options));
        }
        catch (Exception)
        {
            // Сбой настройки не должен ронять экран: значение вернётся к прежнему при следующем
            // чтении, а привязка уже лежит в защищённом хранилище.
        }
    }
}
