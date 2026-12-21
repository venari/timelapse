import { lazy, Suspense } from 'react';
import { BrowserRouter as Router, Routes, Route, Navigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { FaroRoutes } from '@grafana/faro-react';
import { Layout } from '@/components/Layout';
import { PageLoading } from '@/components/PageLoading';
import { Dashboard } from '@/pages/Dashboard';
import { Login } from '@/pages/Login';

// Pages load on first visit, so the sign-in page and dashboard don't wait for charts, maps
// and the rest. Named exports, hence the .then().
const ImageView = lazy(() => import('@/pages/ImageView').then((m) => ({ default: m.ImageView })));
const TelemetryGraph = lazy(() => import('@/pages/TelemetryGraph').then((m) => ({ default: m.TelemetryGraph })));
const LogViewer = lazy(() => import('@/pages/LogViewer').then((m) => ({ default: m.LogViewer })));
const DeviceEdit = lazy(() => import('@/pages/DeviceEdit').then((m) => ({ default: m.DeviceEdit })));
const Locate = lazy(() => import('@/pages/Locate').then((m) => ({ default: m.Locate })));
const EventsIndex = lazy(() => import('@/pages/EventsIndex').then((m) => ({ default: m.EventsIndex })));
const EventCreate = lazy(() => import('@/pages/EventCreate').then((m) => ({ default: m.EventCreate })));
const EventDetail = lazy(() => import('@/pages/EventDetail').then((m) => ({ default: m.EventDetail })));
const EventEdit = lazy(() => import('@/pages/EventEdit').then((m) => ({ default: m.EventEdit })));
const Firmware = lazy(() => import('@/pages/Firmware').then((m) => ({ default: m.Firmware })));
const CameraTrends = lazy(() => import('@/pages/CameraTrends').then((m) => ({ default: m.CameraTrends })));
const Cameras = lazy(() => import('@/pages/Cameras').then((m) => ({ default: m.Cameras })));
const SiteView = lazy(() => import('@/pages/SiteView').then((m) => ({ default: m.SiteView })));
const Teams = lazy(() => import('@/pages/Teams').then((m) => ({ default: m.Teams })));
const TeamView = lazy(() => import('@/pages/TeamView').then((m) => ({ default: m.TeamView })));
const ForgotPassword = lazy(() => import('@/pages/ForgotPassword').then((m) => ({ default: m.ForgotPassword })));
const ResetPassword = lazy(() => import('@/pages/ResetPassword').then((m) => ({ default: m.ResetPassword })));
const ConfirmEmail = lazy(() => import('@/pages/ConfirmEmail').then((m) => ({ default: m.ConfirmEmail })));
const ConfirmEmailChange = lazy(() => import('@/pages/ConfirmEmail').then((m) => ({ default: m.ConfirmEmailChange })));
const Account = lazy(() => import('@/pages/Account').then((m) => ({ default: m.Account })));
const ExternalFeedEdit = lazy(() => import('@/pages/ExternalFeedEdit').then((m) => ({ default: m.ExternalFeedEdit })));
const AcceptInvite = lazy(() => import('@/pages/AcceptInvite').then((m) => ({ default: m.AcceptInvite })));

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 1000 * 60 * 5, // 5 minutes
      retry: 1,
    },
  },
});

function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <Router>
        {/* Reports route changes to Faro; renders plain Routes when Faro is off. */}
        <FaroRoutes routesComponent={Routes}>
          <Route path="/login" element={<Login />} />
          <Route
            path="/invite/:token"
            element={
              <Suspense fallback={<PageLoading />}>
                <AcceptInvite />
              </Suspense>
            }
          />
          {/* Signed-out account pages: password reset and email confirmation links land here. */}
          <Route path="/forgot-password" element={<Suspense fallback={<PageLoading />}><ForgotPassword /></Suspense>} />
          <Route path="/reset-password" element={<Suspense fallback={<PageLoading />}><ResetPassword /></Suspense>} />
          <Route path="/confirm-email" element={<Suspense fallback={<PageLoading />}><ConfirmEmail /></Suspense>} />
          <Route path="/confirm-email-change" element={<Suspense fallback={<PageLoading />}><ConfirmEmailChange /></Suspense>} />
          <Route
            path="/locate"
            element={
              <Suspense fallback={<PageLoading />}>
                <Locate />
              </Suspense>
            }
          />
          <Route element={<Layout />}>
            <Route path="/" element={<Navigate to="/dashboard" replace />} />
            <Route path="/dashboard" element={<Dashboard />} />
            <Route path="/site/:siteId" element={<SiteView />} />
            <Route path="/cameras" element={<Cameras />} />
            <Route path="/cameras/trends" element={<CameraTrends />} />
            <Route path="/teams" element={<Teams />} />
            <Route path="/team/:teamId" element={<TeamView />} />
            <Route path="/team/:teamId/feeds/:feedId" element={<ExternalFeedEdit />} />
            <Route path="/device/:deviceId" element={<ImageView />} />
            <Route path="/device/:deviceId/edit" element={<DeviceEdit />} />
            <Route path="/image-view/:deviceId" element={<ImageView />} />
            <Route path="/telemetry/:deviceId" element={<TelemetryGraph />} />
            <Route path="/logs/:deviceId" element={<LogViewer />} />
            <Route path="/event" element={<EventsIndex />} />
            <Route path="/event/new/:imageId" element={<EventCreate />} />
            <Route path="/event/:eventId" element={<EventDetail />} />
            <Route path="/event/:eventId/edit" element={<EventEdit />} />
            <Route path="/firmware-updates" element={<Firmware />} />
            <Route path="/account" element={<Account />} />
          </Route>
        </FaroRoutes>
      </Router>
    </QueryClientProvider>
  );
}

export default App;
