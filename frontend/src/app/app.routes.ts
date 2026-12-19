import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    redirectTo: 'compound-interest',
  },
  {
    path: 'compound-interest',
    loadComponent: () =>
      import('./features/compound-interest/compound-interest-page').then(
        (m) => m.CompoundInterestPage,
      ),
  },
  {
    path: 'planner',
    loadChildren: () => import('./features/planner/planner.routes').then((m) => m.plannerRoutes),
  },
  {
    path: 'privacy',
    data: { kind: 'privacy' },
    loadComponent: () => import('./features/legal/legal-page').then((m) => m.LegalPage),
  },
  {
    path: 'terms',
    data: { kind: 'terms' },
    loadComponent: () => import('./features/legal/legal-page').then((m) => m.LegalPage),
  },
  { path: '**', redirectTo: 'compound-interest' },
];
