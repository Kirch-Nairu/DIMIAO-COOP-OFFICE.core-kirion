using System.Reflection;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl;
using DiCoPro.Modules.AuditPrivacy;
using DiCoPro.Modules.CapitalDeposits;
using DiCoPro.Modules.CommercialPatronage;
using DiCoPro.Modules.Documents;
using DiCoPro.Modules.Lending;
using DiCoPro.Modules.Membership;
using DiCoPro.Modules.PlatformTenancy;
using DiCoPro.Modules.PolicyRules;
using DiCoPro.Modules.Treasury;
using NetArchTest.Rules;
using Xunit;

namespace DiCoPro.ArchitectureTests;

public sealed class ModularMonolithBoundaryTests
{
    private static readonly Assembly[] ModuleImplementationAssemblies =
    [
        typeof(AuditPrivacyModuleInstaller).Assembly,
        typeof(PlatformTenancyModuleInstaller).Assembly,
        typeof(PolicyRulesModuleInstaller).Assembly,
        typeof(AccountingGlModuleInstaller).Assembly,
        typeof(TreasuryModuleInstaller).Assembly,
        typeof(MembershipModuleInstaller).Assembly,
        typeof(CapitalDepositsModuleInstaller).Assembly,
        typeof(DocumentsModuleInstaller).Assembly,
        typeof(LendingModuleInstaller).Assembly,
        typeof(CommercialPatronageModuleInstaller).Assembly
    ];

    [Fact]
    public void ModuleImplementations_MustNeverReferenceAnotherModuleImplementation()
    {
        var allModuleNames = ModuleImplementationAssemblies
            .Select(a => a.GetName().Name!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var assembly in ModuleImplementationAssemblies)
        {
            var selfName = assembly.GetName().Name!;
            var forbidden = assembly
                .GetReferencedAssemblies()
                .Select(r => r.Name!)
                .Where(name => allModuleNames.Contains(name) && !string.Equals(name, selfName, StringComparison.Ordinal))
                .ToList();

            Assert.True(
                forbidden.Count == 0,
                $"Module '{selfName}' illegally references module implementation(s): {string.Join(", ", forbidden)}. Only *.Contracts assemblies may be referenced.");
        }
    }

    [Fact]
    public void DomainNamespaces_MustNotDependOnInfrastructureFrameworks()
    {
        string[] forbiddenDependencies =
        [
            "Microsoft.AspNetCore",
            "Microsoft.EntityFrameworkCore",
            "Npgsql",
            "QuestPDF"
        ];

        foreach (var assembly in ModuleImplementationAssemblies)
        {
            var result = Types.InAssembly(assembly)
                .That()
                .ResideInNamespaceContaining(".Domain")
                .ShouldNot()
                .HaveDependencyOnAny(forbiddenDependencies)
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"Domain types in {assembly.GetName().Name} illegally depend on infrastructure: {string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void FinancialAndDomainContracts_MustNeverUseFloatingPointTypes()
    {
        var inspectedAssemblies = ModuleImplementationAssemblies
            .Append(typeof(Money).Assembly)
            .Concat(ModuleImplementationAssemblies.SelectMany(a => a.GetReferencedAssemblies()
                .Where(r => r.Name is not null && r.Name.EndsWith(".Contracts", StringComparison.Ordinal))
                .Select(Assembly.Load)))
            .DistinctBy(a => a.FullName);

        var violations = new List<string>();

        foreach (var assembly in inspectedAssemblies)
        {
            var targetTypes = assembly.GetTypes().Where(t =>
                t.Namespace is not null &&
                (t.Namespace.Contains(".Domain", StringComparison.Ordinal) ||
                 t.Namespace.Contains(".Contracts", StringComparison.Ordinal) ||
                 t.Namespace.StartsWith("DiCoPro.BuildingBlocks", StringComparison.Ordinal)));

            foreach (var type in targetTypes)
            {
                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (IsFloatType(prop.PropertyType))
                    {
                        violations.Add($"{type.FullName}.{prop.Name} ({prop.PropertyType.Name})");
                    }
                }

                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (IsFloatType(field.FieldType))
                    {
                        violations.Add($"{type.FullName}.{field.Name} ({field.FieldType.Name})");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            $"Floating-point types are forbidden in financial domain/contracts: {string.Join("; ", violations)}");
    }

    [Fact]
    public void AllTenModules_MustExposeUniqueSchemaNamesAndInstallers()
    {
        var installers = ModuleImplementationAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(IModuleInstaller).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
            .Select(t => (IModuleInstaller)Activator.CreateInstance(t)!)
            .ToList();

        Assert.Equal(10, installers.Count);
        Assert.Equal(10, installers.Select(i => i.SchemaName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(10, installers.Select(i => i.ModuleName).Distinct(StringComparer.Ordinal).Count());
    }

    private static bool IsFloatType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying == typeof(float) || underlying == typeof(double);
    }
}
