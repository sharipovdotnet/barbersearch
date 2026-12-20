using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace BarberSearch.Web.Deployment;

/// <summary>
/// <see cref="IS3LogObjectStore"/> поверх AWS SDK: запись объекта журнала в отдельный бакет.
/// </summary>
/// <remarks>
/// <para>
/// Клиент строится по тем же правилам, что и хранилище фотографий
/// (<c>BarberSearch.Infrastructure.Storage</c>): <c>ServiceURL</c> + <c>ForcePathStyle</c> для
/// MinIO, <c>AuthenticationRegion</c> для подписи. Отдельный клиент не делит состояние с
/// фото-хранилищем: у журнала свой бакет и свой жизненный цикл.
/// </para>
/// <para>
/// Объект — NDJSON, сжатый gzip: <c>Content-Type: application/x-ndjson</c>,
/// <c>Content-Encoding: gzip</c>. Исключения SDK не переводятся: повторы, диагностику и
/// отказ от батча решает <see cref="S3LogSink"/>, а ошибка загрузки не должна ронять приложение.
/// </para>
/// </remarks>
internal sealed class S3LogObjectStore : IS3LogObjectStore, IDisposable
{
    private const string CONTENT_TYPE = "application/x-ndjson";
    private const string CONTENT_ENCODING = "gzip";

    private readonly AmazonS3Client _client;
    private readonly string _bucket;
    private int _disposed;

    /// <summary>
    /// Создаёт транспорт журнала над настроенным клиентом S3.
    /// </summary>
    /// <param name="settings">Проверенные настройки: бакет, адрес, регион и ключи доступа.</param>
    public S3LogObjectStore(S3LoggingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _bucket = settings.Bucket;
        _client = new AmazonS3Client(
            new BasicAWSCredentials(settings.AccessKey, settings.SecretKey),
            new AmazonS3Config
            {
                // MinIO живёт по конкретному адресу и ждёт бакет в пути, а не в поддомене.
                ServiceURL = settings.ServiceUrl,
                ForcePathStyle = settings.ForcePathStyle,

                // MinIO требует подпись с регионом; AWS S3 — свой регион бакета.
                AuthenticationRegion = settings.Region
            });
    }

    /// <inheritdoc />
    public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = content,
            ContentType = CONTENT_TYPE,

            // Потоком владеет вызывающий: SDK не должен закрывать его до Dispose.
            AutoCloseStream = false
        };

        // В AWSSDK.S3 4.x ContentEncoding живёт в коллекции заголовков, а не в самом запросе.
        request.Headers.ContentEncoding = CONTENT_ENCODING;

        await _client.PutObjectAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _client.Dispose();
        }
    }
}
