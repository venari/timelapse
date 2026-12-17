import { WEB_COMMIT } from '@/lib/version';
import axios from 'axios';
import {
  createReactRouterV7Options,
  faro,
  getWebInstrumentations,
  initializeFaro,
  ReactIntegration,
} from '@grafana/faro-react';
import { createRoutesFromChildren, matchRoutes, Routes, useLocation, useNavigationType } from 'react-router-dom';
import { API_BASE_URL } from '@/api/client';

// Grafana Faro front-end telemetry: errors, console errors, web vitals, sessions, route
// changes and API call traces, sent to Grafana Cloud alongside the API's Loki logs.
// The collector URL and environment come from the API (/api/ClientConfig), so one committed
// bundle serves every deployment. No URL configured means Faro stays off.

interface ClientConfig {
  faroUrl: string;
  environment: string;
}

// Don't hold the app up for long if the config call is slow; it starts without Faro instead.
const CONFIG_TIMEOUT_MS = 3000;

export async function startFaro(): Promise<void> {
  try {
    const { data } = await axios.get<ClientConfig>(`${API_BASE_URL}/api/ClientConfig`, {
      timeout: CONFIG_TIMEOUT_MS,
    });
    if (!data.faroUrl) return;

    // Tracing (OpenTelemetry) is most of Faro's weight, so it's only downloaded when it's on.
    const { TracingInstrumentation } = await import('@grafana/faro-web-tracing');

    initializeFaro({
      url: data.faroUrl,
      app: { name: 'timelapse-web', environment: data.environment, version: WEB_COMMIT },
      sessionTracking: { samplingRate: 1, persistent: true },
      instrumentations: [
        ...getWebInstrumentations(),
        // traceparent goes on same-origin calls by default; in dev the API is another origin.
        new TracingInstrumentation(
          API_BASE_URL
            ? { instrumentationOptions: { propagateTraceHeaderCorsUrls: [new RegExp(`^${escapeRegExp(API_BASE_URL)}`)] } }
            : undefined,
        ),
        new ReactIntegration({
          router: createReactRouterV7Options({
            createRoutesFromChildren,
            matchRoutes,
            Routes,
            useLocation,
            useNavigationType,
          }),
        }),
      ],
    });
  } catch (error) {
    console.warn('Front-end telemetry is off: could not load its settings.', error);
  }
}

// Ties the session to the signed-in user, matching the API's UserName log property.
export function setFaroUser(email: string | null | undefined): void {
  if (!faro.api) return;
  if (email) faro.api.setUser({ email, username: email });
  else faro.api.resetUser();
}

function escapeRegExp(s: string): string {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}
