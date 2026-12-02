namespace Raggar.IntegrationTests;

/// <summary>
/// One fixture for every API test class.
/// </summary>
/// <remarks>
/// With <c>IClassFixture</c> each class got its own <see cref="ApiFixture"/>, and xUnit ran the
/// classes in parallel: one fixture's initialization deleted the itest tenants — cascading their
/// spaces away — while the other class was mid-seed, producing a random 23503 foreign key failure.
/// A collection shares one fixture and runs its classes sequentially.
/// </remarks>
[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "Api";
}