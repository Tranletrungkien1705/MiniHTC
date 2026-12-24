import React from 'react'
import ReactDOM from 'react-dom/client'
import { HashRouter } from 'react-router-dom'
import App from './App'
import { VinaI18nProvider } from './vinacore-ui'
import './styles.css'
import './dashboard.css'

ReactDOM.createRoot(document.getElementById('root')).render(
  <React.StrictMode>
    <VinaI18nProvider>
      <HashRouter>
        <App />
      </HashRouter>
    </VinaI18nProvider>
  </React.StrictMode>
)
