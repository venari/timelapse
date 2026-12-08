import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'
import { startFaro } from '@/lib/faro'

// Faro starts first so it sees the first route and any start-up errors. startFaro never
// rejects and gives up after a few seconds.
startFaro().finally(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  )
})
