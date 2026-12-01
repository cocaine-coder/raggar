import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import { App } from './App'
import { createStores } from './stores'

const container = document.getElementById('root')
if (!container) {
  throw new Error('#root is missing from index.html')
}

// One store graph for the whole app: MobX owns state, React only renders it.
const stores = createStores()

createRoot(container).render(
  <StrictMode>
    <App stores={stores} />
  </StrictMode>,
)