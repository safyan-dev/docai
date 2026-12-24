// SSE frame reader (T-25). Extracted verbatim from useWorkspace.send — same
// buffer accumulation, same "\n\n" frame split, same "data: " prefix handling.
export async function readSse(res, onEvent) {
  const reader = res.body.getReader(), dec = new TextDecoder();
  let buf = "";
  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    buf += dec.decode(value, { stream: true });
    const parts = buf.split("\n\n");
    buf = parts.pop();
    for (const p of parts) {
      if (!p.startsWith("data: ")) continue;
      onEvent(JSON.parse(p.slice(6)));
    }
  }
}
