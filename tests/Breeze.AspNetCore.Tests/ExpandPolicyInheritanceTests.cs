using Breeze.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace Breeze.AspNetCore.Tests {

  public class StaffPerson {
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public StaffAddress? Address { get; set; }
    public StaffAddress? Home { get; set; }
  }

  [DenyExpand(nameof(Salary), nameof(Home))]
  public class StaffEmployee : StaffPerson {
    public StaffPayroll? Salary { get; set; }
    public StaffPayroll? Bonus { get; set; }
    public StaffBank? Account { get; set; }
  }

  /// <summary> A second subtype with an Account of its own: Include("Account") loads both. </summary>
  [DenyExpand(nameof(Account))]
  public class StaffContractor : StaffPerson {
    public StaffBank? Account { get; set; }
  }

  /// <summary> Two levels down, with no rule of its own. </summary>
  public class StaffManager : StaffEmployee { }

  [DenyExpand(nameof(Bank))]
  public class StaffPayroll {
    public int Id { get; set; }
    public string Amount { get; set; } = "";
    public StaffBank? Bank { get; set; }
  }

  public class StaffBank { public int Id { get; set; } public string Iban { get; set; } = ""; }
  public class StaffAddress { public int Id { get; set; } public string City { get; set; } = ""; }

  public class StaffContext : DbContext {
    public StaffContext(DbContextOptions<StaffContext> options) : base(options) { }
    public DbSet<StaffPerson> People => Set<StaffPerson>();
    public DbSet<StaffEmployee> Employees => Set<StaffEmployee>();
    public DbSet<StaffContractor> Contractors => Set<StaffContractor>();
    public DbSet<StaffManager> Managers => Set<StaffManager>();
  }

  [Route("staff/[action]")]
  [BreezeQueryFilter]
  public class StaffController : ControllerBase {
    private readonly StaffContext _db;
    public StaffController(StaffContext db) { _db = db; }
    [HttpGet] public IQueryable<StaffPerson> People() => _db.People;
    [HttpGet, BreezeAsyncQueryFilter] public IQueryable<StaffPerson> PeopleViaAsyncFilter() => _db.People;
    [HttpGet] public IQueryable<StaffEmployee> Employees() => _db.Employees;
  }

  /// <summary>
  /// An expand rule holds for every entity of its type, whichever type the endpoint returns.
  /// EF Core's string Include finds navigations on derived types, so the policy has to as well.
  /// </summary>
  public class ExpandPolicyInheritanceTests : IAsyncLifetime {
    private WebApplication _app = null!;

    public async Task InitializeAsync() {
      ExpandPolicy.Reset();
      var builder = WebApplication.CreateBuilder();
      builder.WebHost.UseTestServer();
      builder.Logging.ClearProviders();
      var database = Guid.NewGuid().ToString();
      builder.Services.AddDbContext<StaffContext>(o => o.UseInMemoryDatabase(database));
      builder.Services.AddControllers()
        .AddApplicationPart(typeof(TestHost).Assembly)
        .AddNewtonsoftJson(o => JsonSerializationFns.UpdateWithDefaults(o.SerializerSettings));
      _app = builder.Build();
      _app.MapControllers();
      await _app.StartAsync();

      using var scope = _app.Services.CreateScope();
      var db = scope.ServiceProvider.GetRequiredService<StaffContext>();
      StaffPayroll Pay() => new StaffPayroll { Amount = "SECRET", Bank = new StaffBank { Iban = "SECRET" } };
      db.Add(new StaffEmployee {
        Name = "E", Salary = Pay(), Bonus = Pay(), Account = new StaffBank { Iban = "E-IBAN" },
        Address = new StaffAddress { City = "Oslo" }, Home = new StaffAddress { City = "SECRET" }
      });
      db.Add(new StaffContractor { Name = "C", Account = new StaffBank { Iban = "SECRET" } });
      db.SaveChanges();
    }

    public async Task DisposeAsync() {
      ExpandPolicy.Reset();
      await _app.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string Text)> Get(string action, string expand) {
      using var client = _app.GetTestClient();
      using var response = await client.GetAsync(
        $"/staff/{action}?" + Uri.EscapeDataString($"{{\"expand\":[\"{expand}\"]}}"));
      return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task Refused(string action, string expand, string hop) {
      var (status, text) = await Get(action, expand);
      Assert.True(status == HttpStatusCode.BadRequest, $"{status}: {text}");
      Assert.Contains($"Expand not allowed: {hop}", text);
    }

    private async Task Permitted(string action, string expand, string expected) {
      var (status, text) = await Get(action, expand);
      Assert.True(status == HttpStatusCode.OK, $"{status}: {text}");
      Assert.Contains(expected, text);
    }

    [Theory]
    [InlineData("Employees")]
    [InlineData("People")]
    [InlineData("PeopleViaAsyncFilter")]
    public Task A_navigation_denied_on_a_derived_type_is_refused(string action) => Refused(action, "Salary", "Salary");

    [Fact]
    public Task The_hops_after_a_derived_navigation_are_checked() => Refused("People", "Bonus.Bank", "Bonus.Bank");

    [Fact]
    public Task The_hops_after_it_are_checked_with_slashes_too() => Refused("People", "Bonus/Bank", "Bonus.Bank");

    [Fact]
    public Task A_permitted_navigation_on_a_derived_type_still_works() => Permitted("People", "Bonus", "SECRET");

    [Fact]
    public Task A_navigation_two_subtypes_declare_is_refused_if_either_denies_it() => Refused("People", "Account", "Account");

    [Fact]
    public Task A_base_navigation_a_derived_type_denies_is_refused() => Refused("People", "Home", "Home");

    [Fact]
    public Task A_base_navigation_nobody_denies_still_works() => Permitted("People", "Address", "Oslo");

    [Fact]
    public Task An_unknown_navigation_is_refused() => Refused("People", "Nonsense", "Nonsense");

    [Fact]
    public async Task DenyByDefault_covers_derived_navigations() {
      ExpandPolicy.DenyByDefault = true;
      await Refused("People", "Bonus", "Bonus");
    }

    [Fact]
    public async Task Under_DenyByDefault_an_allow_on_the_declaring_type_is_enough() {
      ExpandPolicy.DenyByDefault = true;
      ExpandPolicy.Allow<StaffPerson>(p => p.Address);
      ExpandPolicy.Allow<StaffEmployee>(e => e.Bonus);
      await Permitted("People", "Bonus", "SECRET");
      await Permitted("People", "Address", "Oslo");
      await Refused("People", "Bonus.Bank", "Bonus.Bank");
    }

    [Fact]
    public async Task A_registered_deny_on_a_base_type_holds_for_derived_types() {
      ExpandPolicy.Deny<StaffPerson>(p => p.Address);
      await Refused("People", "Address", "Address");
      await Refused("Employees", "Address", "Address");
    }

    [Fact]
    public async Task A_derived_type_can_allow_what_its_base_denies() {
      ExpandPolicy.Deny<StaffPerson>(p => p.Address);
      ExpandPolicy.Allow<StaffEmployee>(e => e.Address);
      await Permitted("Employees", "Address", "Oslo");
      await Refused("People", "Address", "Address");
    }
  }
}
