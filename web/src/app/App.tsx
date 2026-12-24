import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { BrowserRouter, Route, Routes } from 'react-router-dom';
import { apiRequest } from '../shared/apiClient';

interface HealthResponse {
  status: string;
  application: string;
  businessDate: string;
  database: string;
  modules: Array<{ moduleName: string; schemaName: string }>;
}

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: 1,
      refetchOnWindowFocus: false,
    },
  },
});

function SystemShell() {
  const healthQuery = useQuery({
    queryKey: ['system-health'],
    queryFn: () => apiRequest<HealthResponse>('/api/v1/health'),
    refetchInterval: 30_000,
  });

  return (
    <div className="min-h-screen bg-[#F7F7F5] text-[#20252B]">
      <header className="border-b border-[#E2E5E9] bg-white px-4 py-3 sm:px-6">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-2">
          <div>
            <p className="text-xs font-semibold uppercase tracking-wide text-[#596375]">
              Standalone Office LAN Server
            </p>
            <h1 className="text-lg font-bold text-[#24364B]">
              DiCoPro MPC — Digital Cooperative Management System
            </h1>
          </div>
          <div className="flex items-center gap-2 text-xs">
            {healthQuery.isError ? (
              <span className="rounded border border-[#E8C0C0] bg-[#FCF2F2] px-2.5 py-1 font-semibold text-[#992F2F]">
                LAN Server Unreachable
              </span>
            ) : (
              <span className="rounded border border-[#C0D4EA] bg-[#EEF4FA] px-2.5 py-1 font-semibold text-[#244A75]">
                LAN Server {healthQuery.data?.status ?? 'Connecting'} · DB {healthQuery.data?.database ?? '...'}
              </span>
            )}
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-7xl p-4 sm:p-6">
        <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
          <h2 className="text-base font-semibold text-[#24364B]">Modular Monolith Foundation Ready</h2>
          <p className="mt-1 text-sm text-[#596375]">
            Business Date (Asia/Manila):{' '}
            <span className="font-mono font-semibold text-[#20252B]">
              {healthQuery.data?.businessDate ?? 'Loading...'}
            </span>
          </p>
          <div className="mt-4 grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-5">
            {(healthQuery.data?.modules ?? []).map((mod) => (
              <div key={mod.moduleName} className="rounded border border-[#E2E5E9] bg-[#F7F7F5] px-3 py-2">
                <div className="text-sm font-semibold text-[#24364B]">{mod.moduleName}</div>
                <div className="font-mono text-xs text-[#596375]">schema: {mod.schemaName}</div>
              </div>
            ))}
          </div>
        </section>
      </main>
    </div>
  );
}

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <Routes>
          <Route path="*" element={<SystemShell />} />
        </Routes>
      </BrowserRouter>
    </QueryClientProvider>
  );
}
