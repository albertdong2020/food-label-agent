import '@fontsource-variable/archivo/wdth.css';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { HowItWorks } from './HowItWorks';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <HowItWorks />
  </StrictMode>,
);
