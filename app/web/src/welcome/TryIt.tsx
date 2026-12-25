import { request, send, settings, status } from "../link";
import { rich, t } from "../text";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import { Do } from "./Do";
import { Enter, Hello, Keys, Skip } from "./parts";
import { hears } from "../voice";
import { Hold, Listen, Loading } from "./Speak";

/** Has the user call the assistant for the first time, talk to it, and give it a first task. */
export function TryIt({ greet }: { greet: boolean }) {
  const { hotkey, tour, mic } = settings.value!;
  const busy = !["idle", "done"].includes(status.value.phase);
  const twice = hotkey.kind === "double";
  const skip = <Skip key="skip" onClick={() => void request("settings.set", { patch: { tour: "off" } }).catch(() => undefined)} />;
  if ((tour === "hold" || tour === "listen") && !hears.value) return <><Loading />{skip}</>;
  if (tour === "hold") return <><Hold />{skip}</>;
  if (tour === "listen") return <><Listen />{skip}</>;
  if (tour === "do") return <Do />;
  if (tour === "say") {
    return (
      <>
        <div class="words called" key="called">
          <h1>{rich("welcome.say.title", { enter: <Enter /> })}</h1>
          <p class="sub">{t(mic.enabled ? "welcome.say.aboutListening" : "welcome.say.about")}</p>
        </div>
        {skip}
      </>
    );
  }
  if (busy) {
    return (
      <>
        <div class="words" key="busy"><h1>{t("welcome.busy.title")}</h1><p class="sub">{t("welcome.busy.about")}</p></div>
        {skip}
      </>
    );
  }
  return (
    <>
      {greet && <Hello />}
      <div class={`words press ${twice ? "twice" : "once"} ${greet ? "greeted" : ""}`} key="press">
        <h1>{rich(twice ? "welcome.call.double" : "welcome.call.press", { keys: <Keys text={keyText(hotkey)} /> })}</h1>
        <p class="sub">{t("welcome.call.about")}</p>
        <p class="late">{t("welcome.call.late")}<Button onClick={() => send({ type: "host.bar" })}>{t("welcome.call.open")}</Button></p>
      </div>
      {skip}
    </>
  );
}
