using CreditSystem.Domain.Abstractions.EventStore;
using FluentAssertions;

namespace CreditSystem.Tests.Domain.Abstractions;

public class ContractStreamCatalogEnumerationTests
{
    private sealed class InMemoryCatalog : IContractStreamCatalog
    {
        private readonly Dictionary<string, List<Guid>> _streams;
        public int Calls { get; private set; }

        public InMemoryCatalog(Dictionary<string, List<Guid>> streams) => _streams = streams;

        public Task<IReadOnlyList<Guid>> GetStreamIdsAsync(
            string streamType, Guid? afterStreamId, int pageSize, CancellationToken ct = default)
        {
            Calls++;
            var all = _streams.TryGetValue(streamType, out var list) ? list.OrderBy(x => x) : Enumerable.Empty<Guid>();
            var page = all.Where(id => afterStreamId is null || id.CompareTo(afterStreamId.Value) > 0)
                          .Take(pageSize).ToList();
            return Task.FromResult<IReadOnlyList<Guid>>(page);
        }

        public Task<IReadOnlyList<Guid>> GetLoanStreamIdsByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());
    }

    private static List<Guid> Ids(int n) => Enumerable.Range(0, n).Select(_ => Guid.NewGuid()).ToList();

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 3)]
    [InlineData(3, 3)]   // múltiplo exacto del tamaño de página
    [InlineData(7, 3)]
    [InlineData(10, 100)]
    public async Task EnumerateAsync_ReturnsEveryStreamExactlyOnce(int total, int pageSize)
    {
        var ids = Ids(total);
        var catalog = new InMemoryCatalog(new() { [ContractStreamTypes.LoanContract] = ids });

        var result = new List<Guid>();
        await foreach (var id in catalog.EnumerateAsync(ContractStreamTypes.LoanContract, pageSize))
            result.Add(id);

        result.Should().BeEquivalentTo(ids);
        result.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task EnumerateAsync_OnlyReturnsRequestedStreamType()
    {
        var loans = Ids(4);
        var lines = Ids(2);
        var catalog = new InMemoryCatalog(new()
        {
            [ContractStreamTypes.LoanContract] = loans,
            [ContractStreamTypes.RevolvingCredit] = lines
        });

        var result = new List<Guid>();
        await foreach (var id in catalog.EnumerateAsync(ContractStreamTypes.RevolvingCredit, 10))
            result.Add(id);

        result.Should().BeEquivalentTo(lines);
    }
}
