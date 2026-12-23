import { useWorkspace } from "./state/useWorkspace.js";
import WorkspaceShell from "./components/WorkspaceShell.jsx";

export default function App() {
  const ws = useWorkspace();
  return <WorkspaceShell ws={ws} />;
}
