using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит запомненный выбор быстрого входа в <see cref="Preferences"/> одной JSON-строкой.
/// </summary>
/// <remarks>
/// Ключ <c>barbersearch.quicksignin.intent</c> лежит рядом с настройками обоих режимов, но
/// отдельно: «Выйти» стирает настройки привязки, а этот выбор обязан пережить выход, иначе
/// предложение включить режим снова не из чего построить. Секретов здесь нет — только режим,
/// идентификатор аккаунта и email. Повреждённая запись считается отсутствующей: приложение
/// не должно падать из-за неё на старте.
/// </remarks>
public sealed class PreferencesQuickSignInIntentStore : IQuickSignInIntentStore
{
    /// <summary>
    /// Ключ настройки в <c>Preferences</c>.
    /// </summary>
    private const string StorageKey = "barbersearch.quicksignin.intent";

    /// <inheritdoc />
    public QuickSignInIntent? Read()
    {
        string raw;

        try
        {
            raw = Preferences.Default.Get(StorageKey, string.Empty);
        }
        catch (Exception)
        {
            return null;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<QuickSignInIntent>(raw, ApiJson.Options);
        }
        catch (JsonException)
        {
            // Запись сделана другой версией приложения и не разбирается — забываем выбор.
            Preferences.Default.Remove(StorageKey);

            return null;
        }
    }

    /// <inheritdoc />
    public void Write(QuickSignInIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);

        try
        {
            Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(intent, ApiJson.Options));
        }
        catch (Exception)
        {
            // Сбой настройки не должен ронять экран: предложение просто не появится.
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        try
        {
            Preferences.Default.Remove(StorageKey);
        }
        catch (Exception)
        {
            // Отказ хранилища не мешает входу: худшее — предложение повторится позже.
        }
    }
}
