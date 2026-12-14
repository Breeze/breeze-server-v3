using Breeze.Persistence;
using Breeze.Persistence.EFCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Newtonsoft.Json.Linq;
using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Breeze.AspNetCore.Tests {

  /// <summary>
  /// A save with <see cref="TransactionType.DbTransaction"/> ends the transaction for EF Core too, so
  /// the context can be used afterwards.
  /// </summary>
  /// <remarks>
  /// <c>EFPersistenceManager</c> used to hand the save the <c>DbTransaction</c> under EF Core's own
  /// transaction. Breeze committed that one, and EF Core, not told, kept it as the current one: the
  /// next save on the context failed (on SQLite, the next query too), and the connection stayed open.
  /// https://github.com/Breeze/breeze-server-v3/issues/6. Over SQLite, since the in-memory provider has no transactions.
  /// </remarks>
  public sealed class DbTransactionTests : IDisposable {

    // Each context opens its own connection to this shared in-memory database, as it would to a real
    // one; _keepAlive only keeps the database from disappearing between them.
    private readonly string _connectionString = $"DataSource={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    private readonly SqliteConnection _keepAlive;
    private readonly CommitCounter _commits = new();
    private readonly PeopleContext _context;
    private readonly EFPersistenceManager<PeopleContext> _manager;

    public DbTransactionTests() {
      _keepAlive = new SqliteConnection(_connectionString);
      _keepAlive.Open();
      _context = NewContext(_commits);
      _context.Database.EnsureCreated();
      _commits.Count = 0;
      _manager = new EFPersistenceManager<PeopleContext>(_context);
    }

    public void Dispose() {
      _context.Dispose();
      _keepAlive.Dispose();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_context_can_query_after_a_save(bool async) {
      await Save(async, 1);

      Assert.Equal(1, _context.People.Count());
      Assert.Null(_context.Database.CurrentTransaction);
      Assert.Null(_manager.EntityTransaction);
      Assert.Equal(ConnectionState.Closed, _context.Database.GetDbConnection().State);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_manager_can_save_twice(bool async) {
      await Save(async, 1);
      await Save(async, 2);

      using var other = NewContext();
      Assert.Equal(2, other.People.Count());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_save_that_fails_is_rolled_back_and_the_context_can_be_used(bool async) {
      _manager.AfterSaveEntitiesDelegate = (_, _) => throw new InvalidOperationException("after save");

      var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Save(async, 1));

      Assert.Equal("after save", e.Message);
      Assert.Equal(0, _context.People.Count());
      Assert.Null(_context.Database.CurrentTransaction);
      Assert.Null(_manager.EntityTransaction);
      Assert.Equal(0, _commits.Count);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_hooks_run_inside_the_transaction(bool async) {
      var inTransaction = 0;
      void Check() {
        Assert.NotNull(_manager.EntityTransaction);
        Assert.Same(_context.Database.CurrentTransaction, _manager.EntityTransaction);
        inTransaction++;
      }
      _manager.BeforeSaveEntitiesDelegate = map => { Check(); return map; };
      _manager.AfterSaveEntitiesDelegate = (_, _) => Check();

      await Save(async, 1);

      Assert.Equal(2, inTransaction);
    }

    /// <summary> EF Core tells its interceptors about the commit, which it can't if Breeze commits past it. </summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Interceptors_see_the_commit(bool async) {
      await Save(async, 1);

      Assert.Equal(1, _commits.Count);
    }

    /// <summary>
    /// SaveChanges and SaveChangesAsync are virtual, so a subclass's version also runs when the caller
    /// has the manager as a <see cref="PersistenceManager"/>. Hidden with <c>new</c>, it was bypassed.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_subclass_can_choose_the_transaction_of_every_save(bool async) {
      var subclass = new TransactionalManager(_context);
      var inTransaction = false;
      subclass.BeforeSaveEntitiesDelegate = map => { inTransaction = subclass.EntityTransaction != null; return map; };
      PersistenceManager manager = subclass;

      var result = async ? await manager.SaveChangesAsync(Bundle(1)) : manager.SaveChanges(Bundle(1));

      Assert.Single(result.Entities!);
      Assert.True(inTransaction);
      Assert.Equal(1, _commits.Count);
    }

    private sealed class TransactionalManager(PeopleContext context) : EFPersistenceManager<PeopleContext>(context) {
      private static readonly TransactionSettings OneTransaction = new() { TransactionType = TransactionType.DbTransaction };

      public override SaveResult SaveChanges(JObject saveBundle, TransactionSettings? transactionSettings = null) =>
        base.SaveChanges(saveBundle, transactionSettings ?? OneTransaction);

      public override Task<SaveResult> SaveChangesAsync(JObject saveBundle, TransactionSettings? transactionSettings = null, CancellationToken cancellationToken = default) =>
        base.SaveChangesAsync(saveBundle, transactionSettings ?? OneTransaction, cancellationToken);
    }

    private PeopleContext NewContext(params IInterceptor[] interceptors) =>
      new(new DbContextOptionsBuilder<PeopleContext>().UseSqlite(_connectionString).AddInterceptors(interceptors).Options);

    private async Task Save(bool async, int id) {
      var settings = new TransactionSettings { TransactionType = TransactionType.DbTransaction };
      if (async) {
        await _manager.SaveChangesAsync(Bundle(id), settings);
      } else {
        _manager.SaveChanges(Bundle(id), settings);
      }
    }

    private static JObject Bundle(int id) => new() {
      ["entities"] = new JArray(new JObject {
        ["PersonId"] = id, ["Nickname"] = "", ["Name"] = "Ann", ["Code"] = "",
        ["entityAspect"] = new JObject {
          ["entityTypeName"] = $"{nameof(Person)}:#{typeof(Person).Namespace}",
          ["entityState"] = "Added",
        },
      }),
      ["saveOptions"] = new JObject(),
    };

    private sealed class CommitCounter : DbTransactionInterceptor {
      public int Count { get; set; }

      public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Count++;

      public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) {
        Count++;
        return Task.CompletedTask;
      }
    }
  }
}
