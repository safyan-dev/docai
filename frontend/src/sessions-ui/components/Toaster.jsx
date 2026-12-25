import { CloseIcon } from "./Icons.jsx";

// Toasts, moved verbatim from the old App.jsx.
export default function Toaster({ toasts, onDismiss }) {
  return (
    <div className="toaster">
      {toasts.map(t => (
        <div className="toast" key={t.id} role="alert">
          <span>{t.message}</span>
          <button onClick={() => onDismiss(t.id)} aria-label="Dismiss notification">
            <CloseIcon />
          </button>
        </div>
      ))}
    </div>
  );
}
