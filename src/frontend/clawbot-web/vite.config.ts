import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import path from "node:path";

// Dev proxy target for the gateway. Override with VITE_PROXY_TARGET, e.g. to point the local FE
// at a remote backend reached through an SSH tunnel.
const apiTarget = process.env.VITE_PROXY_TARGET ?? "http://127.0.0.1:15873";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: {
      "@": path.resolve(__dirname, "src"),
    },
  },
  build: {
    rolldownOptions: {
      checks: {
        invalidAnnotation: false,
      },
    },
  },
  server: {
    port: 15876,
    proxy: {
      "/api": {
        target: apiTarget,
        changeOrigin: true,
      },
      "/auth": {
        target: apiTarget,
        changeOrigin: true,
      },
      "/hubs": { target: apiTarget, ws: true },
    },
  },
});
