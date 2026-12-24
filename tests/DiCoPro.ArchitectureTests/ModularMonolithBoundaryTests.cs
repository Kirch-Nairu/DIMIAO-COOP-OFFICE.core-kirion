using System.Reflection;
using System.Text.RegularExpressions;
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

    private static readonly Assembly[] FinancialModuleAssemblies =
    [
        typeof(AccountingGlModuleInstaller).Assembly,
        typeof(TreasuryModuleInstaller).Assembly,
        typeof(CapitalDepositsModuleInstaller).Assembly,
        typeof(LendingModuleInstaller).Assembly,
        typeof(CommercialPatronageModuleInstaller).Assembly,
        typeof(PolicyRulesModuleInstaller).Assembly
    ];

    private static readonly Dictionary<string, string> ModuleSchemaOwnership = new(StringComparer.Ordinal)
    {
        ["AuditPrivacy"] = "audit",
        ["PlatformTenancy"] = "platform",
        ["PolicyRules"] = "policy",
        ["AccountingGl"] = "accounting",
        ["Treasury"] = "treasury",
        ["Membership"] = "membership",
        ["CapitalDeposits"] = "capital",
        ["Documents"] = "documents",
        ["Lending"] = "lending",
        ["CommercialPatronage"] = "commercial"
    };

    private static readonly Regex SchemaTableReferenceRegex = new(
        @"\b(audit|platform|policy|accounting|treasury|membership|capital|documents|lending|commercial)\.([a-z][a-z0-9_]*)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
    public void ModuleContracts_MustNeverReferenceModuleImplementationsOrInfrastructurePackages()
    {
        var allModuleImplementationNames = ModuleImplementationAssemblies
            .Select(a => a.GetName().Name!)
            .ToHashSet(StringComparer.Ordinal);

        string[] forbiddenInfrastructurePrefixes =
        [
            "Npgsql",
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "QuestPDF"
        ];

        var contractsAssemblies = ModuleImplementationAssemblies
            .SelectMany(a => a.GetReferencedAssemblies())
            .Where(r => r.Name is not null && r.Name.EndsWith(".Contracts", StringComparison.Ordinal))
            .DistinctBy(r => r.Name)
            .Select(Assembly.Load)
            .ToList();

        Assert.Equal(10, contractsAssemblies.Count);

        foreach (var contractAssembly in contractsAssemblies)
        {
            var contractName = contractAssembly.GetName().Name!;
            var forbidden = contractAssembly
                .GetReferencedAssemblies()
                .Select(r => r.Name!)
                .Where(refName =>
                    allModuleImplementationNames.Contains(refName) ||
                    forbiddenInfrastructurePrefixes.Any(p => refName.StartsWith(p, StringComparison.Ordinal)))
                .ToList();

            Assert.True(
                forbidden.Count == 0,
                $"Contracts assembly '{contractName}' illegally references implementation/infrastructure: {string.Join(", ", forbidden)}");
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
    public void FinancialDomainContractsAndServices_MustNeverUseFloatingPointTypes()
    {
        var financialSet = FinancialModuleAssemblies
            .Select(a => a.GetName().Name!)
            .ToHashSet(StringComparer.Ordinal);

        var inspectedAssemblies = ModuleImplementationAssemblies
            .Append(typeof(Money).Assembly)
            .Concat(ModuleImplementationAssemblies.SelectMany(a => a.GetReferencedAssemblies()
                .Where(r => r.Name is not null && r.Name.EndsWith(".Contracts", StringComparison.Ordinal))
                .Select(Assembly.Load)))
            .DistinctBy(a => a.FullName);

        const BindingFlags MemberFlags =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        var violations = new List<string>();

        foreach (var assembly in inspectedAssemblies)
        {
            var isFinancialModule = financialSet.Contains(assembly.GetName().Name!);

            var targetTypes = assembly.GetTypes().Where(t =>
                t.Namespace is not null &&
                !t.Name.StartsWith("<", StringComparison.Ordinal) &&
                (t.Namespace.Contains(".Domain", StringComparison.Ordinal) ||
                 t.Namespace.Contains(".Contracts", StringComparison.Ordinal) ||
                 t.Namespace.StartsWith("DiCoPro.BuildingBlocks", StringComparison.Ordinal) ||
                 (isFinancialModule && t.Namespace.Contains(".Infrastructure", StringComparison.Ordinal))));

            foreach (var type in targetTypes)
            {
                foreach (var prop in type.GetProperties(MemberFlags))
                {
                    if (ContainsFloatType(prop.PropertyType))
                    {
                        violations.Add($"{type.FullName}.{prop.Name} ({prop.PropertyType.Name})");
                    }
                }

                foreach (var field in type.GetFields(MemberFlags))
                {
                    if (ContainsFloatType(field.FieldType))
                    {
                        violations.Add($"{type.FullName}.{field.Name} ({field.FieldType.Name})");
                    }
                }

                foreach (var method in type.GetMethods(MemberFlags))
                {
                    if (method.IsSpecialName)
                    {
                        continue;
                    }

                    if (ContainsFloatType(method.ReturnType))
                    {
                        violations.Add($"{type.FullName}.{method.Name}() returns {method.ReturnType.Name}");
                    }

                    foreach (var param in method.GetParameters())
                    {
                        if (ContainsFloatType(param.ParameterType))
                        {
                            violations.Add($"{type.FullName}.{method.Name}({param.Name}: {param.ParameterType.Name})");
                        }
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            $"Floating-point types are forbidden in financial domain, contracts, and financial infrastructure services: {string.Join("; ", violations)}");
    }

    [Fact]
    public void ModuleImplementations_MustNeverContainCrossSchemaSqlReferences()
    {
        var repoRoot = FindRepositoryRoot();
        var modulesRoot = Path.Combine(repoRoot, "src", "Modules");
        Assert.True(Directory.Exists(modulesRoot), $"Expected modules root directory at {modulesRoot}");

        var violations = new List<string>();

        foreach (var (moduleFolder, ownedSchema) in ModuleSchemaOwnership)
        {
            var implDir = Path.Combine(modulesRoot, moduleFolder, $"DiCoPro.Modules.{moduleFolder}");
            Assert.True(Directory.Exists(implDir), $"Expected module implementation directory at {implDir}");

            foreach (var file in Directory.EnumerateFiles(implDir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var trimmed = lines[i].TrimStart();
                    if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                        trimmed.StartsWith("/*", StringComparison.Ordinal) ||
                        trimmed.StartsWith("*", StringComparison.Ordinal) ||
                        trimmed.StartsWith("using ", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (Match match in SchemaTableReferenceRegex.Matches(lines[i]))
                    {
                        var referencedSchema = match.Groups[1].Value;
                        if (!string.Equals(referencedSchema, ownedSchema, StringComparison.Ordinal))
                        {
                            var relPath = Path.GetRelativePath(repoRoot, file);
                            violations.Add($"{relPath}:{i + 1} ({moduleFolder} owns '{ownedSchema}', illegally referenced '{match.Value}')");
                        }
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            $"Cross-schema SQL references violate modular monolith schema boundaries: {string.Join("; ", violations)}");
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

    private static bool ContainsFloatType(Type type)
    {
        if (type == typeof(float) || type == typeof(double))
        {
            return true;
        }

        if (type.IsByRef || type.IsArray)
        {
            return type.GetElementType() is { } elem && ContainsFloatType(elem);
        }

        if (type.IsGenericType)
        {
            return type.GetGenericArguments().Any(ContainsFloatType);
        }

        return false;
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DiCoPro.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate DiCoPro.sln from test execution base directory.");
    }
}
