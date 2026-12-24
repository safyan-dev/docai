// Inline icon set (spec §10.5): one stroke weight, 16px grid, aria-hidden —
// every icon ships beside a text label; icon-only controls carry aria-label.
const base = {
  width: 16,
  height: 16,
  viewBox: "0 0 16 16",
  fill: "none",
  stroke: "currentColor",
  strokeWidth: 1.5,
  strokeLinecap: "round",
  strokeLinejoin: "round",
  "aria-hidden": true,
  focusable: false,
};

export function PlusIcon() {
  return <svg {...base}><path d="M8 3v10M3 8h10" /></svg>;
}

export function CloseIcon() {
  return <svg {...base}><path d="M4 4l8 8M12 4l-8 8" /></svg>;
}

export function WarningIcon() {
  return <svg {...base}><path d="M8 2.5 14.5 13.5h-13L8 2.5Z" /><path d="M8 6.5v3.5M8 11.8v.2" /></svg>;
}

export function CheckIcon() {
  return <svg {...base}><path d="M3 8.5 6.5 12 13 4.5" /></svg>;
}

export function UploadIcon() {
  return <svg {...base}><path d="M8 10.5v-7M5 6l3-2.5L11 6" /><path d="M3 13h10" /></svg>;
}
