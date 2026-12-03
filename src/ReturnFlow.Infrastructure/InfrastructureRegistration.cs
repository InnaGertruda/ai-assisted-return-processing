using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReturnFlow.Application;
using ReturnFlow.Infrastructure.Ai;
using ReturnFlow.Infrastructure.DemoData;
using ReturnFlow.Infrastructure.Persistence;

namespace ReturnFlow.Infrastructure;

public static class InfrastructureRegistration
{
    public static IServiceCollection AddReturnFlowInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        EnsureDatabaseDirectory(connectionString);
        services.AddDbContext<ReturnFlowDbContext>(options => options.UseSqlite(connectionString));
        var ruleRegistry = BusinessRuleRegistry.LoadDefault();
        var codeBackedImplementations = new CodeBackedRuleImplementationRegistry(
            new[]
            {
                "return-case.single-order",
                "return-item.order-session-scope",
                "return-item.positive-quantity",
                "return-capacity.authoritative-allocation",
                "return-capacity.state-semantics",
                "submission.idempotency",
                "return-capacity.additional-return",
                "interpretation.grounding-and-ambiguity",
                "ai.proposal-trust-boundary",
                "return-item.shipping-line-exclusion",
                "audit.safe-decision-trace",
            }.Select(key => new ExistingStageRuleImplementation(key)));
        codeBackedImplementations.Validate(ruleRegistry);
        services.AddSingleton<IBusinessRuleRegistry>(ruleRegistry);
        services.AddSingleton(codeBackedImplementations);
        services.AddSingleton<BusinessRuleEvaluator>();
        services.AddScoped<IDemoDataStore, SqliteDemoDataStore>();
        services.AddSingleton<IBusinessPolicyStore, InMemoryBusinessPolicyStore>();
        services.AddScoped<IReturnIntentInterpreter, RecordedGroqReturnIntentInterpreter>();
        services.AddScoped<IReturnInterpretationStore, SqliteReturnInterpretationStore>();
        services.AddScoped<IReturnFlowDatabaseInitializer, ReturnFlowDatabaseInitializer>();
        return services;
    }

    private static void EnsureDatabaseDirectory(string connectionString)
    {
        var dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:")
        {
            return;
        }

        var fullPath = Path.GetFullPath(dataSource);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
