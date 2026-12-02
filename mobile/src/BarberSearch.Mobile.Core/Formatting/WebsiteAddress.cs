using System.Text.RegularExpressions;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Адрес сайта в формах салона: без обязательной схемы, но с настоящей доменной зоной.
/// </summary>
/// <remarks>
/// <para>
/// Сервер принимает только абсолютный <c>http(s)</c>-адрес, но человеку в поле
/// «Сайт» естественнее набрать <c>example.ru</c> или <c>www.example.com</c>. Поэтому
/// клиентская проверка требует лишь домен с зоной, а схему дописывает
/// <see cref="Normalize"/>: на сервер по-прежнему уходит абсолютный адрес.
/// </para>
/// <para>
/// Схема необязательна, но если она есть, то только <c>http://</c> или <c>https://</c>:
/// чужой протокол (<c>ftp://…</c>) не станет адресом сайта от подстановки <c>https://</c>.
/// Домен — это минимум две метки через точку, каждая длиной до 63 символов и без дефиса
/// по краям; последняя метка (зона) — не короче двух букв либо punycode <c>xn--…</c>.
/// Путь и параметры после домена разрешены.
/// </para>
/// </remarks>
public static class WebsiteAddress
{
    /// <summary>
    /// Предел длины адреса: домен не принимает длиннее.
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>
    /// Схема, которая дописывается адресу без схемы: сервер принимает только абсолютный адрес.
    /// </summary>
    private const string SecureSchemePrefix = "https://";

    /// <summary>
    /// Разрешённые схемы без разделителя <c>://</c>.
    /// </summary>
    private const string HttpScheme = "http";
    private const string HttpsScheme = "https";

    /// <summary>
    /// Punycode-зона кириллического домена: <c>xn--…</c>.
    /// </summary>
    private const string PunycodePrefix = "xn--";

    /// <summary>
    /// Предел длины одной метки домена.
    /// </summary>
    private const int MaxLabelLength = 63;

    /// <summary>
    /// Предел длины домена целиком: столько допускает DNS.
    /// </summary>
    private const int MaxHostLength = 253;

    /// <summary>
    /// Минимальная длина доменной зоны: <c>.ru</c>, <c>.com</c>.
    /// </summary>
    private const int MinZoneLength = 2;

    /// <summary>
    /// Символы, которые заканчивают домен и начинают путь, параметры или якорь.
    /// </summary>
    private static readonly char[] HostTerminators = ['/', '?', '#'];

    /// <summary>
    /// Необязательная схема в начале адреса: <c>http://</c>, <c>https://</c> или чужая.
    /// </summary>
    private static readonly Regex SchemePattern = new(
        @"^(?<scheme>[A-Za-z][A-Za-z0-9+.-]*)://",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Проверяет необязательный адрес сайта: домен с зоной, схема — только <c>http(s)</c>.
    /// </summary>
    /// <remarks>
    /// Пустое значение для необязательного поля отсеивает вызывающий код: <c>false</c> здесь
    /// значит и «пусто», и «заполнено, но неверно».
    /// </remarks>
    /// <param name="value">Текст поля «Сайт»; <c>null</c> считается пустым.</param>
    /// <returns><c>true</c>, если адрес можно отправлять после <see cref="Normalize"/>.</returns>
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();

        if (trimmed.Length > MaxLength)
        {
            return false;
        }

        // Пробел внутри адреса — почти всегда опечатка, а не часть домена: «example .ru»
        // не должен проходить только потому, что зона формально на месте. @ — это userinfo
        // (user@example.ru), а не часть адреса сайта.
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Contains('@'))
        {
            return false;
        }

        var hostStart = 0;

        var scheme = SchemePattern.Match(trimmed);

        if (scheme.Success)
        {
            if (!IsHttpScheme(scheme.Groups["scheme"].Value))
            {
                return false;
            }

            hostStart = scheme.Length;
        }

        var rest = trimmed[hostStart..];
        var hostEnd = rest.IndexOfAny(HostTerminators);
        var host = hostEnd < 0 ? rest : rest[..hostEnd];

        if (host.Length is 0 or > MaxHostLength)
        {
            return false;
        }

        var labels = host.Split('.');

        if (labels.Length < 2)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (!IsValidLabel(label))
            {
                return false;
            }
        }

        return IsZone(labels[^1]);
    }

    /// <summary>
    /// Приводит адрес к абсолютному виду: дописывает <c>https://</c>, если схемы нет.
    /// </summary>
    /// <remarks>
    /// Уже начатый адрес со схемой возвращается как есть, только без окружающих пробелов:
    /// схему не переписываем, иначе <c>http://</c> молча стал бы <c>https://</c>.
    /// </remarks>
    /// <param name="value">Текст поля «Сайт»; <c>null</c> или пробелы — поля нет.</param>
    /// <returns>Абсолютный адрес либо <c>null</c>, если поле пустое.</returns>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();

        return SchemePattern.IsMatch(trimmed)
            ? trimmed
            : string.Concat(SecureSchemePrefix, trimmed);
    }

    /// <summary>
    /// Проверяет одну метку домена: непустую, не длиннее 63 символов, без дефиса по краям.
    /// </summary>
    /// <param name="label">Метка между точками.</param>
    /// <returns><c>true</c>, если метка допустима.</returns>
    private static bool IsValidLabel(string label)
    {
        if (label.Length is 0 or > MaxLabelLength)
        {
            return false;
        }

        if (label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var symbol in label)
        {
            if (!char.IsLetterOrDigit(symbol) && symbol != '-')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Проверяет доменную зону: минимум две буквы или punycode-запись <c>xn--…</c>.
    /// </summary>
    /// <param name="zone">Последняя метка домена.</param>
    /// <returns><c>true</c>, если зона настоящая.</returns>
    private static bool IsZone(string zone)
    {
        if (zone.Length < MinZoneLength)
        {
            return false;
        }

        if (zone.StartsWith(PunycodePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return zone.Length > PunycodePrefix.Length
                && zone[PunycodePrefix.Length..].All(
                    symbol => char.IsAsciiLetterOrDigit(symbol) || symbol == '-');
        }

        // Буквы, а не цифры: «example.c0» или «example.12» зоной не считаются. Кириллица
        // проходит так же, как латиница, — char.IsLetter не привязан к алфавиту.
        return zone.All(char.IsLetter);
    }

    /// <summary>
    /// Проверяет, что схема адреса — <c>http</c> или <c>https</c>.
    /// </summary>
    /// <param name="scheme">Схема из начала адреса.</param>
    /// <returns><c>true</c> для разрешённых схем в любом регистре.</returns>
    private static bool IsHttpScheme(string scheme) =>
        string.Equals(scheme, HttpScheme, StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, HttpsScheme, StringComparison.OrdinalIgnoreCase);
}
