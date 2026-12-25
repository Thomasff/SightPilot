import type { ComponentChildren } from "preact";
import { effect, signal } from "@preact/signals";
import { useEffect, useState } from "preact/hooks";
import { send, settings, status } from "../link";
import { rich, t } from "../text";
import { changed, example, go, lesson, since, sooner, tour } from "../tour";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import { coming, hears } from "../voice";
import { Know } from "./Know";
import { Enter, Keys, Skip } from "./parts";

const LEARNT_MS = 3500;
const TOUCHED_MS = 700;   // the first press of the hotkey is a touch too

/** How far they are. It stays when the user skips the rest, who may go on with it.
 *  before: the task there was as they asked to be taught; know: which of the things to know is told. */
const place = signal<{ at: "task" | "know" | "start"; before?: { endedAt?: number }; know: number }>({ at: "task", know: 0 });
effect(() => {
  if (["try", "hold", "listen", "say"].includes(tour.value)) place.value = { at: "task", know: 0 };
});
const to = (change: Partial<typeof place.value>) => (place.value = { ...place.peek(), ...change });

/** The first task, which is really done in another window beside this one. Here stands what the user can do meanwhile, and
 *  then what else there is to know. */
export function Do() {
  const { phase, pause, endedAt, outcome } = status.value;
  const over = phase === "idle" || phase === "done";
  const { at, before, know } = place.value;
  const ended = !!before && over && endedAt !== before.endedAt;   // not startedAt: right after a task the core goes on with that one
  // The core's word for a step that waits, whatever the language here.
  // It may find nothing to teach, or fail; then the user decides what comes next.
  const taught = ended && outcome === "ok" && since.value.some((i) => i.kind === "step" && i.at > (before.endedAt ?? 0) && i.text.startsWith("等"));
  const onward = taught || (ended && outcome === "stopped");
  useEffect(() => {
    if (!onward || at !== "task") return;
    const timer = setTimeout(() => to({ at: "know" }), taught ? LEARNT_MS : 0);
    return () => clearTimeout(timer);
  }, [onward]);
  const teach = () => (to({ before: { endedAt } }), send({ type: "say", text: lesson.value }));

  if (at === "start") return <Start />;
  return (
    <>
      {at === "know" ? <Know at={know} onGo={(know) => to({ know })} onDone={() => to({ at: "start" })} />
        : taught ? <Told key="learnt" lit h={t("welcome.learnt.title")} sub={t("welcome.learnt.about")} />
        : ended ? <Missed onLesson={teach} onNext={() => to({ at: "know" })} />
        : phase === "asking" || phase === "error" ? <Asks lesson={!!before} />
        : phase === "paused" && pause?.why === "away" ? <Away app={pause.app!} />
        : before ? <Told key="lesson" h={t("welcome.lesson.title")} sub={t("welcome.lesson.about")} />
        : over ? <Offer onLesson={teach} onNext={() => to({ at: "know" })} />
        : <Going />}
      <Skip key="skip" onClick={() => go("off")} />
    </>
  );
}

function Told(p: { h: ComponentChildren; sub: ComponentChildren; lit?: boolean; look?: string }) {
  return (
    <div class={`words ${p.lit ? "called" : ""} ${p.look ?? ""}`}>
      <h1>{p.h}</h1>
      <p class="sub" role="status">{p.sub}</p>
    </div>
  );
}

/** What it asks stands in the bar. In the lesson a click does not answer it, so there is a way on from here: stopped, it goes on. */
function Asks(p: { lesson: boolean }) {
  return (
    <div class="words" key="asks">
      <h1>{t("welcome.asks.title")}</h1>
      <p class="sub" role="status">{t("welcome.asks.about")}</p>
      {p.lesson && <div class="choices"><Button look="quiet" onClick={() => send({ type: "stop" })}>{t("welcome.next")}</Button></div>}
    </div>
  );
}

/** The user is in another window, which the assistant leaves to them. */
function Away(p: { app: string }) {
  return (
    <div class="words" key="away">
      <h1>{t("welcome.away.title")}</h1>
      <p class="sub" role="status">{t("welcome.away.about", { app: p.app })}</p>
      <div class="choices"><Button look="primary" onClick={() => send({ type: "resume" })}>{t("common.resume")}</Button></div>
    </div>
  );
}

function Going() {
  const { phase, pause, task } = status.value;
  const { mic, hotkey } = settings.value!;
  const touched = phase === "paused" && (pause?.why ?? "touched") === "touched";
  const [rested, setRested] = useState(false);
  useEffect(() => {
    if (!touched) return;
    const timer = setTimeout(() => setRested(true), TOUCHED_MS);
    return () => (clearTimeout(timer), setRested(false));
  }, [touched]);
  const number = sooner(5);   // it goes on while the user reads this
  if (phase === "paused" && pause?.why === "typing") {
    const ready = !mic.enabled && !changed.value && sooner(2);   // as suggest() in bar/state.ts
    return <Told key="typing" lit h={rich("welcome.typing.title", { enter: <Enter /> })} sub={ready ? t("welcome.typing.filled", { words: t("tour.sooner", { number: ready }) }) : t("welcome.typing.about")} />;
  }
  if (touched && rested) return <Told key="touched" lit h={t("welcome.stops.title")} sub={t("welcome.touched.about")} />;
  if (changed.value) return <Told key="changed" lit h={t("welcome.changed.title")} sub={t("welcome.changed.about")} />;
  if (since.value.length === 0) return <Told key="begins" h={t("welcome.begins.title")} sub={task === example.value ? t("welcome.begins.calculator") : t("welcome.begins.about")} />;
  const twice = hotkey.kind === "double";
  return mic.enabled
    ? <Told key="goes" look="now" h={<span>{t("welcome.goes.say")}</span>} sub={number ? t("welcome.goes.example", { words: t("tour.sooner", { number }) }) : t("welcome.goes.about")} />
    : <Told key="goes" look={`now ${twice ? "twice" : ""}`} h={rich(twice ? "welcome.goes.double" : "welcome.goes.press", { keys: <Keys text={keyText(hotkey)} />, press: <span>{t(twice ? "welcome.goes.doubleWord" : "welcome.goes.pressWord")}</span>, change: <span>{t("welcome.goes.changeWord")}</span> })} sub={t("welcome.goes.try")} />;
}

/** The task is over: a step to be taught, or on to the rest. */
function Offer(p: { onLesson: () => void; onNext: () => void }) {
  const failed = status.value.outcome === "failed";
  const again = () => {
    send({ type: "conversation.new" });
    send({ type: "say", text: example.value });
  };
  return (
    <div class="words" key="offer">
      <h1>{failed ? t("welcome.offer.failed") : t("welcome.offer.title")}</h1>
      <p class="sub">{failed ? t("welcome.offer.failedAbout") : t("welcome.offer.about")}</p>
      <div class="choices">
        {failed ? <Button look="primary" onClick={again}>{t("common.again")}</Button> : <Button look="primary" onClick={p.onLesson}>{t("welcome.offer.teach")}</Button>}
        <Button look="quiet" onClick={p.onNext}>{t("welcome.next")}</Button>
      </div>
      {!failed && !changed.value && <p class="late now">{t("welcome.offer.late")}<Button onClick={again}>{t("welcome.offer.lateAgain")}</Button></p>}
    </div>
  );
}

/** The lesson ended without the user having had anything to click. */
function Missed(p: { onLesson: () => void; onNext: () => void }) {
  return (
    <div class="words" key="missed">
      <h1>{t("welcome.missed.title")}</h1>
      <p class="sub">{t("welcome.missed.about")}</p>
      <div class="choices">
        <Button look="primary" onClick={p.onLesson}>{t("welcome.missed.again")}</Button>
        <Button look="quiet" onClick={p.onNext}>{t("welcome.next")}</Button>
      </div>
    </div>
  );
}

const IDEAS = ["web", "sheet", "files", "settings", "learn"] as const;

function Start() {
  return (
    <div class="words ideas" key="start">
      <h1>{t("welcome.ideas.title")}</h1>
      <p class="sub">{t("welcome.ideas.about")}</p>
      <ul>{IDEAS.map((i) => <li key={i}><span>{t(`welcome.ideas.${i}.at`)}</span><q>{t(`welcome.ideas.${i}.say`)}</q></li>)}</ul>
      <Button look="primary" class="next" onClick={() => go("off", ["stay"])}>{t("welcome.start")}</Button>
      <p class="note">{t("welcome.ideas.forgot")}{!hears.value && !coming.value && <><br />{t("welcome.ideas.voice")}</>}</p>
    </div>
  );
}
