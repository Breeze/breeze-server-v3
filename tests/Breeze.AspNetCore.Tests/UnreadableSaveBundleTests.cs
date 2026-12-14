using Breeze.Persistence;
using Breeze.Persistence.EFCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace Breeze.AspNetCore.Tests {

  /// <summary> A save bundle that can't be read is the client's error, 400, not the server's, 500. </summary>
  public sealed class UnreadableSaveBundleTests : IDisposable {

    private const string EntityType = "Person:#Breeze.AspNetCore.Tests";

    // SQLite, since Breeze closes the connection after a save, which the in-memory provider doesn't
    // have. _keepAlive keeps the database from disappearing when it does.
    private readonly SqliteConnection _keepAlive = new($"DataSource={Guid.NewGuid():N};Mode=Memory;Cache=Shared");
    private readonly PeopleContext _context;
    private readonly EFPersistenceManager<PeopleContext> _manager;

    public UnreadableSaveBundleTests() {
      _keepAlive.Open();
      _context = new PeopleContext(new DbContextOptionsBuilder<PeopleContext>().UseSqlite(_keepAlive.ConnectionString).Options);
      _context.Database.EnsureCreated();
      _manager = new EFPersistenceManager<PeopleContext>(_context);
    }

    public void Dispose() {
      _context.Dispose();
      _keepAlive.Dispose();
    }

    public static TheoryData<string?> UnreadableBundles => new() {
      // Not a save bundle. Null is what [FromBody] gives for a body that isn't JSON.
      null,
      "{}",
      "{ entities: 'none', saveOptions: {} }",
      "{ entities: [{ PersonId: 1 }], saveOptions: {} }",
      // Values the property can't hold.
      Bundle("'one'"),
      Bundle("1e30"),
      Bundle("99999999999"),
      Bundle("null"),
      // An unknown entity type, a name that isn't one, and an unknown state.
      Bundle("1", entityType: "Nobody:#Breeze.AspNetCore.Tests"),
      Bundle("1", entityType: "Person"),
      Bundle("1", entityState: "Broken"),
    };

    [Theory, MemberData(nameof(UnreadableBundles))]
    public async Task An_unreadable_bundle_is_reported_as_such(string? json) {
      var hooks = 0;
      _manager.BeforeSaveEntityDelegate = _ => { hooks++; return true; };
      var bundle = json == null ? null! : JObject.Parse(json);

      var sync = Assert.Throws<UnreadableSaveBundleException>(() => _manager.SaveChanges(bundle));
      var async = await Assert.ThrowsAsync<UnreadableSaveBundleException>(() => _manager.SaveChangesAsync(bundle));

      Assert.NotNull(sync.InnerException);
      Assert.NotNull(async.InnerException);
      Assert.Equal(0, hooks);
    }

    [Fact]
    public async Task The_manager_can_save_after_an_unreadable_bundle() {
      await Assert.ThrowsAsync<UnreadableSaveBundleException>(() => _manager.SaveChangesAsync(JObject.Parse(Bundle("'one'"))));

      await _manager.SaveChangesAsync(JObject.Parse(Bundle("1")));

      Assert.Equal(1, await _context.People.CountAsync());
    }

    /// <summary> Only reading is covered: what a hook throws reaches the caller as it is. </summary>
    [Fact]
    public async Task An_exception_from_a_hook_is_not_wrapped() {
      _manager.BeforeSaveEntityDelegate = _ => throw new FormatException("from the hook");

      var e = await Assert.ThrowsAsync<FormatException>(() => _manager.SaveChangesAsync(JObject.Parse(Bundle("1"))));

      Assert.Equal("from the hook", e.Message);
    }

    [Fact]
    public void The_filter_answers_400_with_its_own_problem_type() {
      var error = Filter(new GlobalExceptionFilter());

      Assert.Equal(400, error.Status);
      Assert.Equal("Bad Request", error.Title);
      Assert.Equal(UnreadableSaveBundleException.ProblemTypeUri, error.Type);
      Assert.Equal("The save bundle could not be read.--not a date", error.Detail);
    }

    [Fact]
    public void The_application_can_map_it_to_another_status() {
      Assert.Equal(422, Filter(new GlobalExceptionFilter { StatusCodeForException = _ => HttpStatusCode.UnprocessableEntity }).Status);
      Assert.Equal(400, Filter(new GlobalExceptionFilter { StatusCodeForException = _ => null }).Status);
    }

    private static ErrorDto Filter(GlobalExceptionFilter filter) {
      var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
      var context = new ExceptionContext(action, new List<IFilterMetadata>()) {
        Exception = new UnreadableSaveBundleException(new FormatException("not a date")),
      };
      filter.OnException(context);
      var result = Assert.IsType<ObjectResult>(context.Result);
      var error = Assert.IsType<ErrorDto>(result.Value);
      Assert.Equal(error.Status, result.StatusCode);
      return error;
    }

    private static string Bundle(string personId, string entityType = EntityType, string entityState = "Added") =>
      $$"""
      { "entities": [{ "PersonId": {{personId}}, "Name": "Ann",
                       "entityAspect": { "entityTypeName": "{{entityType}}", "entityState": "{{entityState}}" } }],
        "saveOptions": {} }
      """;
  }
}
