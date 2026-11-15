using System.Text.RegularExpressions;
using CreditSystem.Application.Job;
using CreditSystem.Domain.Abstractions.Services;
using FluentAssertions;
using MediatR;

namespace CreditSystem.Tests.Architecture;

/// <summary>
/// Conformidad con D-00 (Docs/guia-core-bancario.md): los eventos son la única verdad, solo decide el aggregate
/// y las proyecciones (rm_*) son solo de lectura.
///
/// Las excepciones transitorias están listadas explícitamente, cada una con el cambio que la elimina.
/// Agregar una excepción nueva exige justificarla aquí; si una excepción deja de ser necesaria, la prueba
/// falla para obligar a retirarla.
/// </summary>
public class D00ConformanceTests
{
    private static readonly Type[] DecisionForbiddenDependencies =
    {
        typeof(ILoanQueryService),
        typeof(IRevolvingCreditQueryService)
    };

    /// <summary>Tipos de Application que aún deciden con una consulta de lectura, y el cambio que lo corrige.</summary>
    private static readonly Dictionary<string, string> KnownDecisionExceptions = new()
    {
    };

    /// <summary>(archivo, tabla) con escrituras a rm_* fuera de un proyector.</summary>
    private static readonly Dictionary<(string File, string Table), string> KnownProjectionWriteExceptions = new()
    {
        [("PaymentTrackingRepository.cs", "rm_payment_tracking")] = "payment-channel-hardening",
        [("ProcessPaymentConsumer.cs", "rm_payment_tracking")] = "payment-channel-hardening",
        [("ProcessRevolvingPaymentConsumer.cs", "rm_payment_tracking")] = "payment-channel-hardening"
    };

    private static IEnumerable<Type> DecisionMakers()
    {
        var assembly = typeof(IRiskClassificationJob).Assembly;
        foreach (var type in assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract))
        {
            var isJob = type.Namespace == "CreditSystem.Application.Job";
            var isCommandHandler = type.GetInterfaces().Any(i =>
                i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) &&
                i.GetGenericArguments()[0].Name.EndsWith("Command", StringComparison.Ordinal));

            if (isJob || isCommandHandler)
                yield return type;
        }
    }

    private static bool DependsOnReadQuery(Type type) =>
        type.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Any(p => DecisionForbiddenDependencies.Contains(p.ParameterType));

    [Fact]
    public void Jobs_and_command_handlers_do_not_depend_on_read_query_services()
    {
        var offenders = DecisionMakers()
            .Where(DependsOnReadQuery)
            .Select(t => t.Name)
            .Where(name => !KnownDecisionExceptions.ContainsKey(name))
            .ToList();

        offenders.Should().BeEmpty(
            "D-00: las decisiones las toma el aggregate; un job o comando no puede decidir con ILoanQueryService " +
            "ni IRevolvingCreditQueryService (lecturas de proyecciones)");
    }

    [Fact]
    public void Known_decision_exceptions_are_still_violations()
    {
        var current = DecisionMakers().Where(DependsOnReadQuery).Select(t => t.Name).ToHashSet();

        var stale = KnownDecisionExceptions.Keys.Where(k => !current.Contains(k)).ToList();

        stale.Should().BeEmpty("la excepción ya no aplica: retírala de KnownDecisionExceptions");
    }

    [Fact]
    public void Only_projectors_write_to_read_model_tables()
    {
        var violations = FindProjectionWrites()
            .Where(w => !KnownProjectionWriteExceptions.ContainsKey((w.File, w.Table)))
            .Select(w => $"{w.File}: escribe en {w.Table}")
            .Distinct()
            .ToList();

        violations.Should().BeEmpty(
            "D-00: las tablas rm_* solo se escriben desde clases proyector (*Projector.cs)");
    }

    [Fact]
    public void Known_projection_write_exceptions_are_still_violations()
    {
        var current = FindProjectionWrites().Select(w => (w.File, w.Table)).ToHashSet();

        var stale = KnownProjectionWriteExceptions.Keys.Where(k => !current.Contains(k)).ToList();

        stale.Should().BeEmpty("la excepción ya no aplica: retírala de KnownProjectionWriteExceptions");
    }

    private static readonly Regex WriteToReadModel = new(
        @"\b(?:INSERT\s+INTO|UPDATE|DELETE\s+FROM)\s+(rm_\w+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static IEnumerable<(string File, string Table)> FindProjectionWrites()
    {
        var coreRoot = Path.Combine(FindRepositoryRoot(), "Src", "Core");

        var files = Directory.EnumerateFiles(coreRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f =>
            {
                var normalized = f.Replace('\\', '/');
                return !normalized.Contains("/obj/") && !normalized.Contains("/bin/")
                       && !normalized.Contains("/CreditSystem.Tests/")
                       && !f.EndsWith("Projector.cs", StringComparison.Ordinal);
            });

        foreach (var file in files)
            foreach (Match m in WriteToReadModel.Matches(File.ReadAllText(file)))
                yield return (Path.GetFileName(file), m.Groups[1].Value.ToLowerInvariant());
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CreditBackend.sln")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("CreditBackend.sln not found above test directory");
    }
}
