# Breeze .NET Server release notes

What changed in each release of the Breeze .NET packages 8.x, for people using them. Upgrading an
application from 7.x is covered in [UPGRADE.md](./UPGRADE.md).

---

## 8.0.5 — unreleased

### Security

**With entity inheritance, a client could expand navigations that `ExpandPolicy` should refuse.**

This affects applications that use entity inheritance and rely on `[DenyExpand]`, `[AllowExpand]` or
`ExpandPolicy` to keep related data from the client. There, anyone allowed to run the query could
read the related rows, in three cases. Say `Employee` derives from `Person`:

- `Salary` is declared on `Employee`, and the query returns `Person`. No rule was applied to
  `expand=Salary`, not even `DenyByDefault`, nor to the rest of a longer path such as `Salary.Bank`.
- `Home` is declared on `Person`, and `Employee` has `[DenyExpand("Home")]`. A query that returns
  `Person` loaded it for the employees too.
- `ExpandPolicy.Deny<Person>(p => p.Home)` was not applied to a query that returns `Employee`.

*Cause.* The policy looked a navigation up on the queried type only, and permitted a path it couldn't
resolve. EF Core's `Include` looks on the derived types as well.

*Fix, in 8.0.5.* A navigation the queried type doesn't have is looked up on the types derived from it,
and judged by their rules; if several declare it, all of them must permit it. A deny holds for every
entity of its type, whichever type the query returns. A path that names no navigation is refused. See
[Declare which navigations may be expanded](https://breeze.github.io/breeze-server-v3/guide/security#declare-which-navigations-may-be-expanded).

*When you upgrade.* Expect 400 Bad Request, "Expand not allowed", where a query got through before:

- An `expand` with an unknown name answers 400 even if you declare no rules. With EF Core it failed
  with an exception.
- With `DenyByDefault`, a derived type's navigations have to be allowed on the type that declares them,
  for queries over the base type too.
- An explicit `ExpandPolicy.Allow<Employee>` naming a navigation still lifts a deny registered on
  `Person`, for queries that return `Employee`.

A registered allow-list is still not inherited: `ExpandPolicy.Allow<Person>` does not restrict queries
that return `Employee`. Register one for `Employee` too.

*Workaround on 8.0.4.* Set `MaxDepth = 0` on the queries that return a base type, which refuses every
`expand` there; other queries that can reach a base type through a navigation need a `MaxDepth` that
stops short of it. For the other two cases, repeat the deny on the other type: `[DenyExpand("Home")]`
on `Person`, or `ExpandPolicy.Deny<Employee>`.

Reported by [kta1kri](https://github.com/kta1kri).

---

## 8.0.4 — 2026-12-13

### Fixed

**A save bundle that can't be read answered 500, as if the server had failed.**

A date that isn't a date, a number too large for its property, an unknown entity type: when a save
bundle couldn't be turned into entities, the deserializer's own exception came out of `SaveChanges`
and `SaveChangesAsync`, and `GlobalExceptionFilter` answered 500 Internal Server Error.

*Fix, in 8.0.4.* They throw an `UnreadableSaveBundleException`, with the original exception as its
`InnerException`, and the filter answers 400 Bad Request with the problem type
`https://breeze.github.io/problems/unreadable-save-bundle`. A status your `StatusCodeForException`
returns still wins. See
[Error handling](https://breeze.github.io/breeze-server-v3/guide/error-handling#unreadable-save-bundles).

*When you upgrade.* If you catch `JsonException` or the like around a save, catch
`UnreadableSaveBundleException` instead. A `StatusCodeForException` that recognizes those types should
look at `ex.GetBaseException()`, or leave it to the new default.

*Workaround on 8.0.3.* Have `StatusCodeForException` return `HttpStatusCode.BadRequest` for a
`Newtonsoft.Json.JsonException`. That covers most bad values, but not an unknown entity type, for
instance. Remove it once you upgrade.

### Changed

**`SaveChanges` and `SaveChangesAsync` can be overridden.** They are now `virtual` in
`PersistenceManager`, for EF Core and NHibernate alike. Override them for what goes around the whole
save, such as choosing its transaction; the hooks and `SaveChangesCore` run too late for that. See
[The PersistenceManager](https://breeze.github.io/breeze-server-v3/guide/persistence-manager#overriding-the-whole-save).

Existing code is unaffected. If your subclass hides either method with `new`, change that to
`override`: a caller that has the manager as its base type bypasses a hidden method.

---

## 8.0.3 — 2026-12-12

### Fixed

**With EF Core, the `DbContext` couldn't save again after a save with `TransactionType.DbTransaction`**
([#6](https://github.com/Breeze/breeze-server-v3/issues/6)).

The save itself was committed, or rolled back, correctly. But a second save on the same context
failed with "The connection is already in a transaction and cannot participate in another
transaction", and so did `Database.BeginTransaction()`; the context's own `SaveChanges` failed on SQL
Server too, and on SQLite so did a query. The connection stayed open until the context was disposed,
and EF Core's transaction interceptors weren't told about the commit or rollback. An application that
makes one save per request, and nothing after it, didn't notice. `TransactionType.None`, the default,
and `TransactionScope` were not affected, nor was NHibernate.

*Cause.* `EFPersistenceManager` started an EF Core transaction, but ended the `DbTransaction`
underneath it, so EF Core kept the finished transaction as the context's current one.

*Fix, in 8.0.3.* The save ends EF Core's own transaction. Afterwards `EntityTransaction` and
`Database.CurrentTransaction` are null, and the connection is closed.

*Workaround on 8.0.2.* Dispose EF Core's transaction after the save, whether it succeeded or not. It
is harmless on 8.0.3; remove it once you upgrade.

```csharp
try {
  return await manager.SaveChangesAsync(bundle, settings);
} finally {
  manager.EntityTransaction?.Dispose();
}
```

### Changed

**`EFPersistenceManager.BeginTransaction` and `BeginTransactionAsync` return a wrapper.** These
protected methods used to return the provider's own transaction. If your subclass casts the result, to
`SqlTransaction` for instance, use `EntityTransaction.GetDbTransaction()` instead.

---

## 8.0.2 — 2026-11-27

### Fixed

**`[Required(AllowEmptyStrings = true)]` did not reach the client.**

The EF Core metadata builder published a plain `required` validator for every non-nullable data
property and ignored `RequiredAttribute.AllowEmptyStrings`. A string declared
`[Required(AllowEmptyStrings = true)]` - not null, but `''` is a value - failed validation on the
client when empty, although the server's data annotations accepted it. A model over a schema whose
non-nullable string columns hold empty strings saw every untouched empty field on a form fail.

*Fix, in 8.0.2.* Such a property gets `{ "name": "required", "allowEmptyStrings": true }`, which the
client's `Validator.required` already honours. Every other `required` is unchanged, and so is the
NHibernate builder. New API: a `MetaDataProperty.AddValidators(Type, MemberInfo?)` overload and
`RequiredMetaValidator`. See [Metadata](https://breeze.github.io/breeze-server-v3/guide/metadata).

*Workaround on 8.0.1.* Override `BuildJsonMetadata` in your persistence manager and add
`"allowEmptyStrings": true` to the `required` validator of those properties. Remove the override
once you upgrade.

---

## 8.0.1 — 2026-11-23

### Fixed

**`expand` was ignored until the first persistence manager had been created.**

A query with `expand` answered 200 with every expanded navigation empty, as if the client had not
asked for it, until something created a persistence manager: a Metadata request or a save. A
Breeze client fetches metadata before its first query, so it never noticed. Any other first caller
after a restart did: a script, Swagger UI, an integration test host.

*Cause.* `EntityQuery.ApplyExpand` is a no-op until a persistence package plugs in its own, and
`EFPersistenceManager` (and `NHPersistenceManager`, for its query hooks) did that only in its
static constructor.

*Fix, in 8.0.1.* `[BreezeQueryFilter]` and `[BreezeAsyncQueryFilter]` install the provider's
hooks themselves, on the first query over that provider's queryable. The installers are also
public, as `EFQueryHooks.Install()` and `NHQueryHooks.Install()`.

*Workaround on 8.0.0.* Run the persistence manager's static constructor at startup:

```csharp
System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
    typeof(EFPersistenceManager<MyDbContext>).TypeHandle);
```

It is harmless on 8.0.1; remove it once you upgrade.

### Changed

**A query filter attribute keeps the limits of a wider one.**

The filter nearest the action runs the query, so a global
`BreezeQueryFilterAttribute { MaxTake = 1000, MaxDepth = 2 }` never reached an action whose
controller or method carried its own `[BreezeQueryFilter]`, and that attribute's unset limits
meant *unlimited*. A bare `[BreezeQueryFilter]` on a controller lifted the global limits for every
query with a query string.

*In 8.0.1,* a limit an attribute leaves unset comes from the nearest Breeze query filter at a
wider scope (the controller's, then a global one), for `[BreezeQueryFilter]` and
`[BreezeAsyncQueryFilter]` alike. With no wider filter nothing changes, and an explicit `-1` still
means unlimited. If you relied on a bare attribute to lift a global limit, set that limit to `-1`
on it. See [Make the query limits global](https://breeze.github.io/breeze-server-v3/guide/security#make-the-query-limits-global-not-per-controller).

*Workaround on 8.0.0.* Give every attribute both `MaxTake` and `MaxDepth` explicitly.

---

## 8.0.0 — 2026-09-30

The first release of the Breeze .NET Server 8: .NET 8, 9 and 10, with the same package IDs as 7.x.
Every consumer-facing change from 7.x is described in [UPGRADE.md](./UPGRADE.md).
