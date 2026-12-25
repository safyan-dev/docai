/** @type {import('tailwindcss').Config} */
export default {
  content: ["./index.html", "./src/**/*.{js,jsx}"],
  theme: {
    extend: {
      colors: {
        canvas: "var(--cci-canvas)",
        surface: "var(--cci-surface)",
        hairline: "var(--cci-hairline)",
        navy: "var(--cci-navy)",
        slate: {
          DEFAULT: "var(--cci-slate)",
          light: "var(--cci-slate-light)",
          edge: "var(--cci-slate-edge)",
        },
        ink: {
          DEFAULT: "var(--cci-ink)",
          muted: "var(--cci-ink-muted)",
        },
        primary: {
          DEFAULT: "var(--cci-primary)",
          foreground: "var(--cci-on-primary)",
          edge: "var(--cci-primary-edge)",
          glow: "var(--cci-primary-glow)",
        },
        badge: {
          green: "var(--cci-badge-green)",
          "green-ink": "var(--cci-badge-green-ink)",
          blue: "var(--cci-badge-blue)",
          "blue-ink": "var(--cci-badge-blue-ink)",
          coral: "var(--cci-badge-coral)",
          "coral-ink": "var(--cci-badge-coral-ink)",
          cream: "var(--cci-badge-cream)",
          "cream-ink": "var(--cci-badge-cream-ink)",
        },
        background: "var(--background)",
        foreground: "var(--foreground)",
        card: {
          DEFAULT: "var(--card)",
          foreground: "var(--card-foreground)",
        },
        border: "var(--border)",
        ring: "var(--ring)",
      },
      borderRadius: {
        lg: "16px",
        sm: "8px",
        xs: "6px",
        full: "9999px",
      },
      fontFamily: {
        sans: ["Inter", "system-ui", "sans-serif"],
        display: ["Space Grotesk", "Inter", "sans-serif"],
        mono: ["Space Mono", "ui-monospace", "monospace"],
      },
      fontSize: {
        badge: ["10px", { lineHeight: "1.2", fontWeight: "700" }],
      },
    },
  },
  plugins: [],
};