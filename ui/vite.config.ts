// SPDX-License-Identifier: MIT
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// In development the C# host (Melvor.Host) serves /api and /icons; proxy them.
// In the packaged exe the host serves this build directly, so no proxy is involved.
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      "/api": "http://127.0.0.1:5177",
      "/icons": "http://127.0.0.1:5177",
    },
  },
});
