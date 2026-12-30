using MediatR;
using Nimbus.Application.Common.Exceptions;
using Nimbus.Application.Common.Interfaces;
namespace Nimbus.Application.Features.Maps.Queries.GetMapTile;

/// <summary>Hands out a tile from <see cref="IMapTileSource" /> (cached there). A tile the provider cannot deliver is a 502.</summary>
public sealed class GetMapTileQueryHandler : IRequestHandler<GetMapTileQuery, MapTile>
{
    private readonly IMapTileSource _tiles;

    public GetMapTileQueryHandler(IMapTileSource tiles)
    {
        _tiles = tiles;
    }

    public async Task<MapTile> Handle(GetMapTileQuery request, CancellationToken ct)
    {
        var result = await _tiles.GetTileAsync(request.Z, request.X, request.Y, ct);
        return result is { IsSuccess: true, Value: { } tile } ? tile : throw new ProviderUnavailableException("The map tile service");
    }
}
