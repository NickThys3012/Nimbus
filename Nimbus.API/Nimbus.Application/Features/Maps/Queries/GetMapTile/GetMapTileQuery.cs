using MediatR;
using Nimbus.Application.Common.Interfaces;
namespace Nimbus.Application.Features.Maps.Queries.GetMapTile;

/// <summary>One map tile for the same-origin tile proxy (issue #55). Reads only, stores nothing per user.</summary>
public sealed record GetMapTileQuery(int Z, int X, int Y) : IRequest<MapTile>;
