using Nimbus.Application.Common;
using Nimbus.Application.Common.Exceptions;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Maps.Queries.GetMapTile;
namespace Nimbus.Application.Tests;

/// <summary>Issue #55: only real tiles reach the provider, and a provider failure is a 502, not an empty image.</summary>
public class GetMapTileHandlerTests
{
    private sealed class FakeTiles(ProviderResult<MapTile> result) : IMapTileSource
    {
        public (int Z, int X, int Y)? Asked;

        public Task<ProviderResult<MapTile>> GetTileAsync(int z, int x, int y, CancellationToken ct = default)
        {
            Asked = (z, x, y);
            return Task.FromResult(result);
        }
    }

    [Test]
    public async Task ReturnsTheTileFromTheSource()
    {
        var tile = new MapTile([1, 2, 3], "image/png", TimeSpan.FromDays(7));
        var source = new FakeTiles(ProviderResult.Ok(tile));

        var result = await new GetMapTileQueryHandler(source).Handle(new GetMapTileQuery(12, 2104, 1366), default);

        Assert.That(result, Is.SameAs(tile));
        Assert.That(source.Asked, Is.EqualTo((12, 2104, 1366)));
    }

    [Test]
    public void AProviderFailure_IsProviderUnavailable()
    {
        var handler = new GetMapTileQueryHandler(new FakeTiles(ProviderResult.Fail<MapTile>("Map tile: down")));

        Assert.ThrowsAsync<ProviderUnavailableException>(() => handler.Handle(new GetMapTileQuery(1, 0, 0), default));
    }

    [TestCase(0, 0, 0, true)]
    [TestCase(1, 1, 1, true)]
    [TestCase(12, 4095, 4095, true)]
    [TestCase(19, 524287, 0, true)]
    [TestCase(-1, 0, 0, false)]
    [TestCase(20, 0, 0, false)]
    [TestCase(0, 1, 0, false)]
    [TestCase(1, 2, 0, false)]
    [TestCase(1, 0, 2, false)]
    [TestCase(12, 4096, 0, false)]
    [TestCase(5, -1, 0, false)]
    [TestCase(5, 0, -1, false)]
    public void TheValidator_AcceptsOnlyTilesInsideTheGrid(int z, int x, int y, bool valid)
    {
        Assert.That(new GetMapTileQueryValidator().Validate(new GetMapTileQuery(z, x, y)).IsValid, Is.EqualTo(valid));
    }
}
