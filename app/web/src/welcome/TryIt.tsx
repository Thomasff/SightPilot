import { useEffect } from "preact/hooks";
import { request, send, settings, status } from "../link";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import { Hello, Keys, Skip } from "./parts";
import { Hold, Listen } from "./Speak";

/** Has the user call the assistant for the first time, and talk to it. The bar takes over from there, see bar/tour.ts. */
export function TryIt({ greet }: { greet: boolean }) {
  const { hotkey, tour, mic } = settings.value!;
  const busy = !["idle", "done"].includes(status.value.phase);
  const twice = hotkey.kind === "double";
  // It has begun: this window would only be in the way.
  useEffect(() => () => {
    if (settings.peek()!.tour === "do") send({ type: "host.close" });
  }, []);
  const skip = <Skip key="skip" onClick={() => void request("settings.set", { patch: { tour: "off" } }).catch(() => undefined)} />;
  if (tour === "hold") return <><Hold />{skip}</>;
  if (tour === "listen") return <><Listen />{skip}</>;
  if (tour === "say") {
    return (
      <>
        <div class="words called" key="called">
          <h1>按 <kbd>回车</kbd> 开始</h1>
          <p class="sub">句子已经填在状态条里。{mic.enabled && "框里有字时，我先不听。"}</p>
        </div>
        {skip}
      </>
    );
  }
  if (busy) {
    return (
      <>
        <div class="words" key="busy"><h1>正在做一件事</h1><p class="sub">做完后就可以开始。</p></div>
        {skip}
      </>
    );
  }
  return (
    <>
      {greet && <Hello />}
      <div class={`words press ${twice ? "twice" : "once"} ${greet ? "greeted" : ""}`} key="press">
        <h1>{twice ? "双击" : "按"} <Keys text={keyText(hotkey)} /> 叫我</h1>
        <p class="sub">在任何软件里都行。先试一次，约一分半。</p>
        <p class="late">没反应？<Button onClick={() => send({ type: "host.bar" })}>直接打开</Button></p>
      </div>
      {skip}
    </>
  );
}
