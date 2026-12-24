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
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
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
    public StaffWage? Pay { get; set; }
  }

  /// <summary> A second subtype with an Account of its own: Include("Account") loads both. </summary>
  [DenyExpand(nameof(Account))]
  public class StaffContractor : StaffPerson {
    public StaffBank? Account { get; set; }
    public StaffFee? Pay { get; set; }
  }

  /// <summary> Employee.Pay and Contractor.Pay share a name but not a type, and only this one permits Bank. </summary>
  public class StaffWage { public int Id { get; set; } public StaffBank? Bank { get; set; } }

  [DenyExpand(nameof(Bank))]
  public class StaffFee { public int Id { get; set; } public StaffBank? Bank { get; set; } }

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

  /// <summary> The base of a hierarchy whose derived types are in two other assemblies. </summary>
  public class RemotePerson {
    public int Id { get; set; }
    public StaffAddress? Home { get; set; }
  }

  /// <summary>
  /// Its model has RemoteEmployee, from a second assembly, and RemoteManager, from a third, which has
  /// [DenyExpand("Home")]. Both are loaded only when EF builds the model.
  /// </summary>
  public class RemoteContext : DbContext {
    public RemoteContext(DbContextOptions<RemoteContext> options) : base(options) { }
    public DbSet<RemotePerson> People => Set<RemotePerson>();

    public static Assembly? ManagerAssembly { get; private set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder) {
      var employee = DefineDerived("RemoteEmployee", typeof(RemotePerson));
      var manager = DefineDerived("RemoteManager", employee, nameof(RemotePerson.Home));
      ManagerAssembly = manager.Assembly;
      modelBuilder.Entity(employee);
      modelBuilder.Entity(manager);
    }

    /// <summary> An empty class in an assembly of its own, compiled and loaded like any other. </summary>
    private static Type DefineDerived(string name, Type baseType, params string[] denied) {
      var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
      var type = assembly.DefineDynamicModule(name).DefineType(name, TypeAttributes.Public | TypeAttributes.Class, baseType);
      type.DefineDefaultConstructor(MethodAttributes.Public);
      if (denied.Length > 0) {
        type.SetCustomAttribute(new CustomAttributeBuilder(
          typeof(DenyExpandAttribute).GetConstructor(new[] { typeof(string[]) })!, new object[] { denied }));
      }
      type.CreateType();
      using var stream = new MemoryStream();
      assembly.Save(stream);
      stream.Position = 0;
      return AssemblyLoadContext.Default.LoadFromStream(stream).GetType(name, throwOnError: true)!;
    }
  }

  [Route("remote/[action]")]
  [BreezeQueryFilter]
  public class RemoteController : ControllerBase {
    private readonly RemoteContext _db;
    public RemoteController(RemoteContext db) { _db = db; }
    [HttpGet] public IQueryable<RemotePerson> People() => _db.People;
  }

  [Route("staff/[action]")]
  [BreezeQueryFilter]
  public class StaffController : ControllerBase {
    private readonly StaffContext _db;
    public StaffController(StaffContext db) { _db = db; }
    [HttpGet] public IQueryable<StaffPerson> People() => _db.People;
    [HttpGet, BreezeAsyncQueryFilter] public IQueryable<StaffPerson> PeopleViaAsyncFilter() => _db.People;
    [HttpGet] public IQueryable<StaffEmployee> Employees() => _db.Employees;
    [HttpGet] public IQueryable<StaffContractor> Contractors() => _db.Contractors;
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
      builder.Services.AddDbContext<RemoteContext>(o => o.UseInMemoryDatabase(database + "-remote"));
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
      var path = action.Contains('/') ? action : "staff/" + action;
      using var client = _app.GetTestClient();
      using var response = await client.GetAsync(
        $"/{path}?" + Uri.EscapeDataString($"{{\"expand\":[\"{expand}\"]}}"));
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

    [Theory]
    [InlineData("People")]
    [InlineData("Contractors")]
    public Task Every_target_of_a_navigation_two_subtypes_declare_is_checked(string action) => Refused(action, "Pay.Bank", "Pay.Bank");

    [Fact]
    public async Task The_navigation_itself_and_the_permitted_target_still_work() {
      await Permitted("People", "Pay", "StaffEmployee");
      await Permitted("Employees", "Pay.Bank", "StaffEmployee");
    }

    [Fact]
    public async Task A_deny_in_an_assembly_that_does_not_reference_the_base_types_is_found() {
      await Refused("remote/People", "Home", "Home");

      // What makes this the hard case: the compiler records only the references it needs.
      Assert.DoesNotContain(RemoteContext.ManagerAssembly!.GetReferencedAssemblies(),
        r => r.Name == typeof(RemotePerson).Assembly.GetName().Name);
    }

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
