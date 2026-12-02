using System.Data.Common;
using BoardOil.Abstractions;
using BoardOil.Abstractions.Card;
using BoardOil.Abstractions.DataAccess;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Common;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Ef;
using BoardOil.Ef.DependencyInjection;
using BoardOil.Services.DependencyInjection;
using BoardOil.Services.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoardOil.Services.Tests;

public sealed class CardUpdateConcurrencyTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("boardoil-card-update-");
    private readonly CardReadGate _readGate = new();
    private readonly TransactionStarts _transactionStarts = new();
    private DbContextOptions<BoardOilDbContext> _readOptions = null!;
    private ServiceProvider _provider = null!;
    private int _actorId;
    private int _boardId;
    private int _cardId;

    public async ValueTask InitializeAsync()
    {
        var connectionString = $"Data Source={Path.Combine(_directory.FullName, "test.db")};Pooling=False";
        _readOptions = new DbContextOptionsBuilder<BoardOilDbContext>().UseSqlite(connectionString).Options;
        await using var db = new BoardOilDbContext(_readOptions);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        var actor = new EntityUser
        {
            UserName = "actor", Email = "actor@test", PasswordHash = "unused", Role = UserRole.Admin, IsActive = true
        };
        db.Users.Add(actor);
        await db.SaveChangesAsync();
        _actorId = actor.Id;
        var board = new FluentBoardBuilder(db, "Board", DateTime.UtcNow, _actorId)
            .AddColumn("Todo").AddCard("Original title", "Original description").Build();
        _boardId = board.BoardId;
        _cardId = board.GetCard("Todo", "Original title").BoardCardId;

        var options = new DbContextOptionsBuilder<BoardOilDbContext>().UseSqlite(connectionString)
            .AddInterceptors(_readGate, _transactionStarts).Options;
        var services = new ServiceCollection();
        services.AddBoardOilServices();
        services.AddBoardOilEfInfrastructure(connectionString);
        services.AddSingleton<IDbContextFactory>(new TestDbContextFactory(options));
        services.AddScoped<IBoardEvents, TestBoardEvents>();
        _provider = services.BuildServiceProvider();
    }

    [Fact]
    public async Task OverlappingTagReplacements_ShouldStoreOnlyTheSecondList()
    {
        _readGate.PauseInsideTransaction = true;
        var first = Task.Run(() => UpdateAsync(new(TagNames: new(["First"]))));
        Task<(ApiResult<CardDto> Result, TestBoardEvents Events)> second;
        try
        {
            await _readGate.Entered.Task.WaitAsync(Timeout);
            second = Task.Run(() => UpdateAsync(new(TagNames: new(["Second"]))));
            await _transactionStarts.SecondAttempt.Task.WaitAsync(Timeout);
        }
        finally
        {
            _readGate.Release.TrySetResult();
            await first.WaitAsync(Timeout);
        }

        Assert.True((await first).Result.Success);
        var (result, _) = await second.WaitAsync(Timeout);
        Assert.True(result.Success, result.Message);
        await using var db = new BoardOilDbContext(_readOptions);
        Assert.Equal(["Second"], await db.CardTags.Select(link => link.Tag.Name).ToArrayAsync());
    }

    [Fact]
    public async Task Update_ShouldBroadcastChangesCommittedByAnotherUpdateBeforeTheReload()
    {
        var first = Task.Run(() => UpdateAsync(new(Title: new("Updated title"))));
        try
        {
            await _readGate.Entered.Task.WaitAsync(Timeout);
            var (second, _) = await UpdateAsync(new(Description: new("Updated description")));
            Assert.True(second.Success, second.Message);
        }
        finally
        {
            _readGate.Release.TrySetResult();
            await first.WaitAsync(Timeout);
        }

        var (result, events) = await first;
        Assert.True(result.Success, result.Message);
        var published = Assert.Single(events.CardUpdatedEvents).Card;
        Assert.Equal("Updated title", published.Title);
        Assert.Equal("Updated description", published.Description);
    }

    private async Task<(ApiResult<CardDto> Result, TestBoardEvents Events)> UpdateAsync(CardChanges changes)
    {
        await using var scope = _provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICardService>()
            .ApplyCardChangesAsync(_boardId, _cardId, changes, _actorId);
        return (result, (TestBoardEvents)scope.ServiceProvider.GetRequiredService<IBoardEvents>());
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        _directory.Delete(recursive: true);
    }

    private sealed class CardReadGate : DbCommandInterceptor
    {
        private int _paused;

        public bool PauseInsideTransaction { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if ((command.Transaction is not null) == PauseInsideTransaction
                && command.CommandText.Contains("FROM \"Cards\"", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _paused, 1) == 0)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(Timeout, cancellationToken);
            }
            return result;
        }
    }

    private sealed class TransactionStarts : DbTransactionInterceptor
    {
        private int _attempts;

        public TaskCompletionSource SecondAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
        {
            if (Interlocked.Increment(ref _attempts) == 2)
            {
                SecondAttempt.TrySetResult();
            }
            return result;
        }
    }
}
