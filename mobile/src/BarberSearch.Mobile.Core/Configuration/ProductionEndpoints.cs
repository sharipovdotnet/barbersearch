namespace BarberSearch.Mobile.Core.Configuration;

/// <summary>
/// Публичный адрес production-стенда: один домен за Caddy отдаёт и сайт, и API.
/// </summary>
/// <remarks>
/// <para>
/// Стенд собран по топологии «один origin»: Caddy терминирует TLS на <c>klipp.pro</c>,
/// SPA лежит в корне, а <c>/api</c> проксируется в API. Поэтому база у клиента и у сайта
/// одна и та же, и склейка относительных путей (<c>api/v1/…</c> у клиента, <c>privacy</c>
/// у «Политики») даёт верные адреса без второго хоста и без портов.
/// </para>
/// <para>
/// Схема — <c>https</c>, порт не задан. Это не косметика: в iOS-сборке нет ATS-исключений,
/// а Play помечает приложение с открытым трафиком, поэтому адрес стенда обязан быть по TLS.
/// Локальный бэкенд по <c>http</c> остаётся в <see cref="DevelopmentEndpoints"/> и
/// включается флагом сборки <c>-p:LocalBackend=true</c>.
/// </para>
/// </remarks>
public static class ProductionEndpoints
{
    /// <summary>
    /// Корень стенда с завершающим слэшем: <c>https://klipp.pro/</c>.
    /// </summary>
    /// <remarks>
    /// Слэш обязателен по той же причине, что и в <see cref="Api.BarberSearchApiOptions"/>:
    /// без него <see cref="Uri"/> считает последний сегмент адреса файлом и отбрасывает его
    /// при склейке с относительным путём.
    /// </remarks>
    public const string BaseAddress = "https://klipp.pro/";
}
