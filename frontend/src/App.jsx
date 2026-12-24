import { useWorkspace } from "./sessions-ui/state/useWorkspace.js";
import ChatWorkspace from "./sessions-ui/components/ChatWorkspace.jsx";

export default function App() {
  const ws = useWorkspace();
  return <ChatWorkspace ws={ws} />;
}
