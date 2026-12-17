import path from "path"
import { execSync } from "child_process"
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// The git commit the web app is built from, shown in its footer next to the API's (see
// src/lib/version.ts). The deploy workflow builds on GitHub, which sets GITHUB_SHA; a local
// build asks git, marked -dirty when there are uncommitted changes.
function buildCommit(): string {
  if (process.env.GITHUB_SHA) return process.env.GITHUB_SHA
  try {
    const sha = execSync("git rev-parse HEAD").toString().trim()
    const dirty = execSync("git status --porcelain").toString().trim() !== ""
    return sha + (dirty ? "-dirty" : "")
  } catch {
    return "unknown"
  }
}

// https://vite.dev/config/
export default defineConfig(({ command }) => ({
  plugins: [react()],
  define: {
    __APP_COMMIT__: JSON.stringify(buildCommit()),
  },
  resolve: {
    alias: {
      "@": path.resolve(__dirname, "./src"),
    },
  },
  // Only applied for `vite build` (production), not `vite`/`vite preview` - those
  // serve from their own standalone dev server and redirect "/" to `base` itself,
  // which would break the normal `npm run dev` workflow. In production the built
  // app is embedded into the API's wwwroot and served by the same ASP.NET host (see
  // Program.cs's MapFallbackToFile routes). The deploy workflow runs this build; the output isn't
// committed. `base` is a fixed, absolute asset prefix
  // distinct from the human-facing routes (/dashboard, /device, ...) so built JS/CSS
  // resolve correctly no matter which route served index.html.
  base: command === "build" ? "/dist/" : "/",
  build: {
    outDir: "../timelapse.api/wwwroot/dist",
    emptyOutDir: true,
  },
}))
