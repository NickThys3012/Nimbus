using System.Collections.Concurrent;
using Nimbus.Domain.Enums;
using Nimbus.Domain.Interfaces;
using Nimbus.Domain.ValueObjects;
namespace Nimbus.Api.Tests.Integration;

/// <summary>
///     In-process stand-in for the S3/MinIO store, registered by <see cref="NimbusApiFactory" />. The test host has no
///     object storage configured, so resolving the real <c>S3ObjectStorageService</c> fails the <c>Storage:*</c> options
///     validation and every endpoint that touches storage (flight detail, images, delete) answered 500. The real S3
///     implementation is covered against a MinIO container in <c>S3ObjectStorageServiceTests</c>.
/// </summary>
public sealed class InMemoryObjectStorage : IObjectStorageService
{
    private readonly ConcurrentDictionary<(StorageBucket Bucket, string Key), (byte[] Bytes, string ContentType)> _objects = new();

    public async Task UploadAsync(StorageBucket bucket, ObjectKey key, ObjectUpload upload, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await upload.Content.CopyToAsync(buffer, cancellationToken);
        _objects[(bucket, key.Value)] = (buffer.ToArray(), upload.ContentType);
    }

    public Task<ObjectDownload?> DownloadAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_objects.TryGetValue((bucket, key.Value), out var o)
            ? new ObjectDownload(new MemoryStream(o.Bytes, writable: false), o.ContentType, o.Bytes.LongLength)
            : null);
    }

    public Task DeleteAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default)
    {
        _objects.TryRemove((bucket, key.Value), out _);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(StorageBucket bucket, ObjectKey key, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_objects.ContainsKey((bucket, key.Value)));
    }

    public Task<Uri> GetPresignedDownloadUrlAsync(StorageBucket bucket, ObjectKey key)
    {
        return Task.FromResult(new Uri($"https://storage.test/{bucket}/{Uri.EscapeDataString(key.Value)}"));
    }
}
