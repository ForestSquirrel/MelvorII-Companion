import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";
import "./styles.css";
import "./themes.css";
import { applyTheme, loadTheme } from "./data/theme";
import { applyUiScale, loadUiScale } from "./data/uiScale";

// Before the first render, so the saved theme shows without a flash of the default.
applyTheme(loadTheme());
applyUiScale(loadUiScale());

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
