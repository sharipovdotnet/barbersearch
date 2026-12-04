using System.Text.Json.Nodes;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Конверт над парой: AES-GCM, версия блоба и поведение на повреждение.
/// </summary>
/// <remarks>
/// Ни одно повреждение не должно бросать исключение наружу: как и обычное хранилище, конверт
/// считает испорченный блоб отсутствием сессии, иначе приложение не запустится после
/// восстановления из резервной копии или чужого ключа.
/// </remarks>
public sealed class SealedSecretStoreTests
{
    [Fact]
    public async Task SealAsync_ThenUnsealAsync_RoundTripsSecret()
    {
        var keys = new FakeSessionKeyProvider();
        var blobs = new FakeSealedBlobStore();
        var store = new SealedSecretStore(keys, blobs);

        Assert.True(await store.SealAsync("access-1;refresh-1"));
        Assert.Equal(1, blobs.Sets);
        Assert.NotNull(blobs.Blob);
        Assert.True(await store.ExistsAsync());

        var secret = await store.UnsealAsync("Подтвердите личность");

        Assert.Equal("access-1;refresh-1", secret);
        Assert.Equal(SealedReadFailure.None, store.LastFailure);

        // Ключ этого запуска уже разблокирован: распечатывание не показывает диалог.
        Assert.Equal(0, keys.GetCalls);
    }

    [Fact]
    public async Task UnsealAsync_TamperedTag_ReturnsNullDropsBlobAndReportsCorrupt()
    {
        var keys = new FakeSessionKeyProvider();
        var blobs = new FakeSealedBlobStore();
        var store = new SealedSecretStore(keys, blobs);
        await store.SealAsync("access-1;refresh-1");

        var payload = JsonNode.Parse(blobs.Blob!)!;
        payload["tag"] = JsonValue.Create(Convert.ToBase64String(new byte[16]));
        blobs.Blob = payload.ToJsonString();

        var secret = await store.UnsealAsync("Подтвердите личность");

        Assert.Null(secret);
        Assert.Equal(SealedReadFailure.Corrupt, store.LastFailure);
        Assert.Null(blobs.Blob);
        Assert.Equal(1, blobs.Removes);
    }

    [Fact]
    public async Task UnsealAsync_ForeignKey_ReturnsNullAndDropsBlob()
    {
        var keys = new FakeSessionKeyProvider();
        var blobs = new FakeSealedBlobStore();
        var store = new SealedSecretStore(keys, blobs);
        await store.SealAsync("access-1;refresh-1");

        var foreignKey = new byte[32];
        Array.Fill(foreignKey, (byte)0x7F);
        keys.Key = foreignKey;

        var secret = await store.UnsealAsync("Подтвердите личность");

        Assert.Null(secret);
        Assert.Equal(SealedReadFailure.Corrupt, store.LastFailure);
        Assert.Null(blobs.Blob);
    }

    [Fact]
    public async Task UnsealAsync_GetKeyDenied_ReturnsNullWithoutThrowing()
    {
        var keys = new FakeSessionKeyProvider();
        var blobs = new FakeSealedBlobStore();
        var store = new SealedSecretStore(keys, blobs);
        await store.SealAsync("access-1;refresh-1");

        // Ключ этого запуска не разблокирован, а диалог человек отклонил.
        keys.HasUnlockedKey = false;
        keys.ReadFailure = SessionKeyFailure.Denied;

        string? secret = null;
        var exception = await Record.ExceptionAsync(async () =>
        {
            secret = await store.UnsealAsync("Подтвердите личность");
        });

        Assert.Null(exception);
        Assert.Null(secret);
        Assert.Equal(SealedReadFailure.Denied, store.LastFailure);
        Assert.Equal(1, keys.GetCalls);

        // Отказ не удаляет блоб: он не виноват в том, что палец был не тот.
        Assert.NotNull(blobs.Blob);
    }

    [Fact]
    public async Task SealAsync_NoUnlockedKey_ReturnsFalseAndWritesNothing()
    {
        var keys = new FakeSessionKeyProvider { HasUnlockedKey = false };
        var blobs = new FakeSealedBlobStore();
        var store = new SealedSecretStore(keys, blobs);

        var sealedOk = await store.SealAsync("access-1;refresh-1");

        Assert.False(sealedOk);
        Assert.Equal(0, blobs.Sets);
        Assert.Null(blobs.Blob);
        Assert.False(await store.ExistsAsync());
        Assert.Equal(SealedReadFailure.Missing, store.LastFailure);
    }
}
