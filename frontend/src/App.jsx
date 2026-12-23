import { useWorkspace } from "./state/useWorkspace.js";
import ChatWorkspace from "./components/ChatWorkspace.jsx";

export default function App() {
  const ws = useWorkspace();
  return <ChatWorkspace ws={ws} />;
}
