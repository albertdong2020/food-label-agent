import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

export default defineConfig({
  plugins: [react()],
  server: { proxy: { '/api': 'http://localhost:5190' } }, // dotnet run --project src/FoodLabel.McpServer
  build: {
    outDir: '../FoodLabel.McpServer/wwwroot', // the server serves the built pages from here
    emptyOutDir: true,
    rolldownOptions: { input: ['index.html', 'privacy/index.html'] }, // two pages, no router
    assetsInlineLimit: 0, // the content security policy only allows files of this site
  },
  test: { environment: 'jsdom', globals: true },
});
