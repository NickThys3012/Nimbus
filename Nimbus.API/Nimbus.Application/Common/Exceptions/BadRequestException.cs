using FluentValidation.Results;
namespace Nimbus.Application.Common.Exceptions;

/// <summary>
///     Invalid input that an endpoint's contract says is a 400 rather than the usual 422 (for example a malformed bounding box,
///     issue #56). Carries field errors like <see cref="ValidationException" />, which it extends.
/// </summary>
public class BadRequestException : ValidationException
{
    public BadRequestException(IEnumerable<ValidationFailure> failures) : base(failures) {}
}
