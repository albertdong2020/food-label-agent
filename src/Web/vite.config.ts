import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  plugins: [react(), {
    // One page shows every product, as in PageFiles.cs of the server.
    name: 'product-addresses',
    configureServer: (server) => {
      server.middlewares.use((request: { url?: string }, _, next) => {
        if (/^\/products\/[^/.?]+\/?(\?|$)/.test(request.url ?? '')) request.url = '/products/index.html';
        next();
      });
    },
  }],
  server: { proxy: { '/api': 'http://localhost:5190' } }, // dotnet run --project src/FoodLabel.McpServer
  build: {
    outDir: '../FoodLabel.McpServer/wwwroot', // the server serves the built pages from here
    emptyOutDir: true,
    rolldownOptions: { input: ['index.html', 'privacy/index.html', 'products/index.html', 'how-it-works/index.html'] }, // separate pages, no router
    assetsInlineLimit: 0, // the content security policy only allows files of this site
  },
  test: { environment: 'jsdom', globals: true },
});
