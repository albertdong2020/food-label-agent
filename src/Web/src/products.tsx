import '@fontsource-variable/archivo/wdth.css';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { ProductList, ProductPage } from './ProductPages';

// /products/ or /products/soup-08/
const id = location.pathname.split('/')[2];

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    {id ? <ProductPage id={decodeURIComponent(id)} /> : <ProductList />}
  </StrictMode>,
);
