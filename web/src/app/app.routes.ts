import { Routes } from '@angular/router';
import { requireMfa } from './core/auth';

export const routes: Routes = [
  {
    path: 'login',
    loadComponent: () => import('./features/auth/login').then((m) => m.LoginComponent),
  },
  {
    path: 'setup',
    loadComponent: () => import('./features/auth/setup').then((m) => m.SetupComponent),
  },
  {
    path: 'mfa-setup',
    loadComponent: () => import('./features/auth/mfa-setup').then((m) => m.MfaSetupComponent),
  },
  {
    path: '',
    // Lazy: sign-in pages don't download the shell, quick-add and their component dependencies.
    loadComponent: () => import('./shell/shell').then((m) => m.ShellComponent),
    canActivate: [requireMfa],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      {
        path: 'dashboard',
        loadComponent: () =>
          import('./features/dashboard/dashboard').then((m) => m.DashboardComponent),
      },
      {
        path: 'monthly',
        loadComponent: () => import('./features/monthly/monthly').then((m) => m.MonthlyComponent),
      },
      {
        path: 'annual',
        loadComponent: () => import('./features/annual/annual').then((m) => m.AnnualComponent),
      },
      {
        path: 'transactions',
        loadComponent: () =>
          import('./features/transactions/transactions').then((m) => m.TransactionsComponent),
      },
      {
        path: 'inbox',
        loadComponent: () => import('./features/inbox/inbox').then((m) => m.InboxComponent),
      },
      {
        path: 'inbox/rules',
        loadComponent: () => import('./features/inbox/rules').then((m) => m.RulesComponent),
      },
      {
        path: 'recurring',
        loadComponent: () =>
          import('./features/recurring/recurring').then((m) => m.RecurringComponent),
      },
      {
        path: 'budgets',
        loadComponent: () => import('./features/budgets/budgets').then((m) => m.BudgetsComponent),
      },
      {
        path: 'goals',
        loadComponent: () => import('./features/goals/goals').then((m) => m.GoalsComponent),
      },
      {
        path: 'portfolio',
        loadComponent: () =>
          import('./features/portfolio/portfolio').then((m) => m.PortfolioComponent),
      },
      {
        path: 'net-worth',
        loadComponent: () =>
          import('./features/net-worth/net-worth').then((m) => m.NetWorthComponent),
      },
      {
        path: 'connections',
        loadComponent: () =>
          import('./features/connections/connections').then((m) => m.ConnectionsComponent),
      },
      {
        path: 'connections/bank-callback',
        loadComponent: () =>
          import('./features/connections/bank-callback').then((m) => m.BankCallbackComponent),
      },
      {
        path: 'sharing',
        loadComponent: () => import('./features/sharing/sharing').then((m) => m.SharingComponent),
      },
      {
        path: 'loans',
        loadComponent: () => import('./features/loans/loans').then((m) => m.LoansComponent),
      },
      {
        path: 'loans/:accountId',
        loadComponent: () => import('./features/loans/loan').then((m) => m.LoanComponent),
      },
      {
        path: 'accounts',
        loadComponent: () =>
          import('./features/accounts/accounts').then((m) => m.AccountsComponent),
      },
      {
        path: 'categories',
        loadComponent: () =>
          import('./features/categories/categories').then((m) => m.CategoriesComponent),
      },
      // The old spreadsheet importer is gone: imports are the app's own JSON archive, on the export page.
      { path: 'import', redirectTo: 'export' },
      {
        path: 'export',
        loadComponent: () => import('./features/export/export').then((m) => m.ExportComponent),
      },
      {
        path: 'assistant',
        loadComponent: () =>
          import('./features/assistant/assistant').then((m) => m.AssistantComponent),
      },
      {
        path: 'ai',
        loadComponent: () => import('./features/ai/ai-access').then((m) => m.AiAccessComponent),
      },
      {
        path: 'settings',
        loadComponent: () =>
          import('./features/settings/settings').then((m) => m.SettingsComponent),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
