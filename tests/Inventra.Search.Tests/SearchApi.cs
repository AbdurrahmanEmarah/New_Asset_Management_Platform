using Inventra.Contracts.Search;
using Inventra.Testing;

[assembly: AssemblyFixture(typeof(Inventra.Search.Tests.SearchApi))]

namespace Inventra.Search.Tests;

public sealed class SearchApi : ServiceApi<Program>
{
    protected override string Name => "search";
    protected override string ConnectionName => "searchdb";
    protected override Type[] ObservedHandlers => [typeof(ObservedSearchEvents)];
}

public static class ObservedSearchEvents
{
    public static void Handle(SearchIndexRequested m, PublishedEvents e) => e.Add(m);
}
