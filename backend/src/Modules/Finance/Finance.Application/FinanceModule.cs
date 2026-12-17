using FluentValidation;
using Finance.Application.Accounts;
using Finance.Application.BrokerMovements;
using Finance.Application.Budgets;
using Finance.Application.Buckets;
using Finance.Application.Categories;
using Finance.Application.Goals;
using Finance.Application.Interest;
using Finance.Application.Loans;
using Finance.Application.Notifications;
using Finance.Application.Recurring;
using Finance.Application.Sharing;
using Finance.Application.Transactions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Application;

public static class FinanceModule
{
    public static IServiceCollection AddFinanceApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssemblyContaining<TransactionRequestValidator>(includeInternalTypes: true);
        services.AddScoped<RecurringProposer>();
        services.AddScoped<InterestAccrualService>();
        services.AddScoped<Abstractions.IBankInbox, Inbox.BankInbox>();
        services.AddScoped<Abstractions.ActorScope>();
        services.AddScoped<SharedKernel.Notifications.INotificationSource, FinanceNotificationSource>();
        services.AddScoped<SharedKernel.Notifications.INotificationSource, BrokerMovementNotificationSource>();
        services.AddScoped<SharedKernel.Notifications.INotificationSource, Inbox.InboxNotificationSource>();
        return services;
    }

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapAccounts();
        api.MapCategories();
        api.MapBuckets();
        api.MapTransactions();
        api.MapRecurring();
        api.MapBudgets();
        api.MapGoals();
        api.MapInterest();
        api.MapLoans();
        api.MapSharing();
        api.MapBrokerMovements();
        Inbox.InboxEndpoints.MapInbox(api);
        return api;
    }
}
