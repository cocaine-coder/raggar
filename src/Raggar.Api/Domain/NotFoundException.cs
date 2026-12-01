namespace Raggar.Api.Domain;

/// <summary>
/// The caller asked for something that does not exist — or that exists in another tenant.
/// </summary>
/// <remarks>
/// The two cases are deliberately one type: telling a stranger that a space exists but belongs to
/// someone else is a tenant-enumeration oracle. Both answer 404.
/// </remarks>
public sealed class NotFoundException(string message) : Exception(message);