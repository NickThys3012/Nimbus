namespace Nimbus.Contracts.DTOs.Features.Maps;

/// <summary>
///     High-voltage power lines as a GeoJSON <c>FeatureCollection</c> (RFC 7946) of <c>LineString</c> features, ready for a map's
///     GeoJSON layer. <paramref name="Bbox" /> is the area actually searched, [west, south, east, north]: the requested box widened to
///     the cache grid.
/// </summary>
public record PowerLineCollectionDto(string Type, IReadOnlyList<double> Bbox, IReadOnlyList<PowerLineFeatureDto> Features);

/// <summary>One power line. <paramref name="Id" /> is the OpenStreetMap way, e.g. <c>way/23456789</c>.</summary>
public record PowerLineFeatureDto(string Type, string Id, PowerLineGeometryDto Geometry, PowerLinePropertiesDto Properties);

/// <summary>A GeoJSON <c>LineString</c>: positions are [longitude, latitude], in that order as GeoJSON requires.</summary>
public record PowerLineGeometryDto(string Type, IReadOnlyList<IReadOnlyList<double>> Coordinates);

/// <summary><paramref name="VoltageKv" /> is the highest voltage on the line; <paramref name="VoltagesKv" /> all of them, highest first.</summary>
public record PowerLinePropertiesDto(int VoltageKv, IReadOnlyList<int> VoltagesKv, string? Name, string? Operator);
