import { BrowserRouter, NavLink, Route, Routes } from 'react-router-dom'
import { History } from './pages/History'
import { JobDetails } from './pages/JobDetails'
import { StartCrawl } from './pages/StartCrawl'

export default function App() {
  return (
    <BrowserRouter>
      <header className="topbar">
        <span className="brand">
          <span className="brand-mark" aria-hidden="true">◎</span>
          <span className="brand-text">Web Crawler</span>
        </span>
        <nav>
          <NavLink to="/" end>Start Crawl</NavLink>
          <NavLink to="/history">History</NavLink>
        </nav>
      </header>
      <main>
        <Routes>
          <Route path="/" element={<StartCrawl />} />
          <Route path="/jobs/:jobId" element={<JobDetails />} />
          <Route path="/history" element={<History />} />
          <Route path="*" element={<div className="alert">Page not found</div>} />
        </Routes>
      </main>
    </BrowserRouter>
  )
}
