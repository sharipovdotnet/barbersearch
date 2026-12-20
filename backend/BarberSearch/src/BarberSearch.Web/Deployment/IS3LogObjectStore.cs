namespace BarberSearch.Web.Deployment;

/// <summary>
/// Шов объектного хранилища для журнала: принять готовый объект по ключу.
/// </summary>
/// <remarks>
/// Sink не знает про AWS SDK и S3-специфику, поэтому ошибки загрузки и повторы живут в
/// <see cref="S3LogSink"/>, а транспорт — в <see cref="S3LogObjectStore"/>. В тестах шов
/// подменяется фейком без сети.
/// </remarks>
internal interface IS3LogObjectStore
{
    /// <summary>
    /// Загружает объект в бакет журналов.
    /// </summary>
    /// <param name="key">Ключ объекта относительно бакета.</param>
    /// <param name="content">Содержимое объекта; потоком владеет вызывающий.</param>
    /// <param name="cancellationToken">Токен отмены загрузки.</param>
    /// <returns>Задача загрузки.</returns>
    Task PutAsync(string key, Stream content, CancellationToken cancellationToken);
}
