import { useEffect, useState } from "preact/hooks";
import { request, send, settings, status } from "../link";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import "../settings/settings.css";
import "./welcome.css";

const LATE_MS = 10000;

/** Has the user call the assistant for the first time. The bar takes over from there, see bar/tour.ts. */
export function TryIt() {
  const { hotkey, tour } = settings.value!;
  const [late, setLate] = useState(false);
  const busy = !["idle", "done"].includes(status.value.phase);
  useEffect(() => {
    const timer = setTimeout(() => setLate(true), LATE_MS);
    return () => clearTimeout(timer);
  }, []);
  // It has begun: this window would only be in the way.
  useEffect(() => () => {
    if (settings.peek()!.tour === "do") send({ type: "host.close" });
  }, []);
  return (
    <main class="settings welcome">
      <div class="scroll">
        <div class="body try">
          <h1>试一次，约一分钟</h1>
          {tour === "say" ? <p>它来了。句子已经填在状态条里，按回车发出。</p>
            : busy ? <p>助手正在做一件事，等它做完再试。</p>
            : (
              <>
                <p class="press">{hotkey.kind === "double" ? "双击" : "按"} {keyText(hotkey).split(" + ").map((k) => <kbd key={k}>{k}</kbd>)}</p>
                <p>在任何软件里这样按，它就会出来。</p>
                <p class={late ? "late" : "late unseen"}>没反应？<Button onClick={() => send({ type: "host.bar" })}>直接打开</Button></p>
              </>
            )}
        </div>
      </div>
      <footer>
        <div>
          <p>会用到你的密钥，用量很少。</p>
          <Button onClick={() => void request("settings.set", { patch: { tour: "off" } }).catch(() => undefined)}>先不试</Button>
        </div>
      </footer>
    </main>
  );
}
