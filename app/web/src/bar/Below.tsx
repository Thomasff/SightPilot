import { BookOpen, Folder, FolderOpen, MessagesSquare, Settings2, SquarePen, X } from "lucide-preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Confirms } from "../confirm";
import { Changes, Log } from "../history";
import { confirms, conversation, jobs, proposals, request, runs, send, settings, status } from "../link";
import type { Job, Run } from "../protocol";
import { t } from "../text";
import { amount, count } from "../text/format";
import { Button, Dot, Markdown } from "../ui";
import { useArmed } from "../ui/armed";
import { withoutHalfLink, withoutLinks } from "../ui/files";
import { share } from "../ui/numbers";
import {
  answer, answering, answerTo, broken, doing, explaining, foldAnswer, free, fresh, inquiry, listenAlways, live, offer, offering, over, panelOpen, postpone, results, running, say, saying,
} from "./state";
import { pauseText, stateName } from "./Capsule";
import { Lacking, News } from "./News";
import { Hinted, Tour } from "./Steps";

/** Whatever needs more room than the capsule has, unfolded under it, or over it at the bottom of the screen. */
export function Below() {
  const s = status.value;
  const confirm = confirms.value[0];
  const reply = answer.value;
  return (
    <>
      <Announcer />
      {confirm && <Confirms />}
      {s.phase === "error" && s.error && (
        <section class="error">
          <p>{s.error.text}</p>
          {["key", "quota"].includes(s.error.kind) && <Button onClick={() => send({ type: "host.manager", page: { tab: "key" } })}>{t("bar.toSettings")}</Button>}
          {s.error.canRetry && <Button look="primary" onClick={() => send({ type: "retry" })}>{t("common.retry")}</Button>}
        </section>
      )}
      {broken.value && (
        <section class="error">
          <p>{t("bar.broken")}</p>
          <Button look="primary" onClick={() => send({ type: "job.resume", conversation: broken.value!.conversation, id: broken.value!.id })}>{t("common.resume")}</Button>
        </section>
      )}
      {s.phase === "asking" && s.question && !confirm && (
        <section class="question">
          <Markdown text={s.question.text} />
          {s.question.options && (
            <div class="options">
              {s.question.options.map((o) => <Button key={o} onClick={() => say(o, true)}>{o}</Button>)}
            </div>
          )}
        </section>
      )}
      {explaining.value === "voice" && <Lacking />}
      {explaining.value === "listening" && (
        <section class="question">
          <p>{t("bar.listenAlways")}</p>
          <div class="options">
            <Button look="primary" onClick={() => listenAlways(true)}>{t("common.turnOn")}</Button>
            <Button onClick={() => (explaining.value = false)}>{t("common.cancel")}</Button>
          </div>
        </section>
      )}
      {inquiry.value && <Inquiry job={inquiry.value} />}
      {running.value.length > 0 && <section class="runs">{running.value.map((r) => <Running key={r.id} run={r} />)}</section>}
      {saying.value && <p class="say">{saying.value}</p>}
      {reply !== undefined && <Reply text={reply} />}
      {results.value.length > 0 && (
        <section class="results">
          {results.value.map((r) => (
            <div key={r.id}>
              {r.text && <Markdown text={r.text} />}
              {r.files && <Changes conversation={conversation.value!.id} files={r.files} />}
            </div>
          ))}
        </section>
      )}
      <News />
      <Tour />
      <Hinted />
      {panelOpen.value && <Panel />}
      {offer.value && <Offer key={`${offer.value.conversation} ${offer.value.id}`} job={offer.value} />}
      {offering.value && (
        <section class="proposals">
          <Button look="quiet" icon={<BookOpen size={15} />} onClick={() => send({ type: "host.manager", page: { tab: "proposals" } })}>
            {t("bar.proposals", { count: proposals.value })}
          </Button>
        </section>
      )}
    </>
  );
}

function Reply({ text }: { text: string }) {
  const { writing } = status.value;
  const el = useRef<HTMLElement>(null);
  const reading = useRef(false);   // the user scrolled up in what is being written
  useLayoutEffect(() => {
    if (writing && !reading.current) el.current!.scrollTop = el.current!.scrollHeight;
  }, [writing, text]);
  return (
    <section class="reply" ref={el} onScroll={(e) => {
      const { scrollHeight, scrollTop, clientHeight } = e.currentTarget;
      reading.current = scrollHeight - scrollTop - clientHeight > 24;
    }}>
      <Markdown text={writing ? withoutHalfLink(text) : text} />
      {!over.value && <Button look="quiet" icon={<X size={14} />} label={t("bar.foldAnswer")} onClick={foldAnswer} />}
    </section>
  );
}

/** Which work this is about, and whose. */
const whose = (j: Job) => (j.from ? t("bar.job.whoseFrom", { title: j.title, from: j.from }) : t("bar.job.whose", { title: j.title }));

function Inquiry({ job }: { job: Job }) {
  return (
    <section class="question">
      <small data-hint={whose(job)}>{whose(job)}</small>
      <p>{job.question}</p>
      <div class="options">
        {!answering.value && <Button onClick={() => answerTo(job)}>{t("bar.job.answer")}</Button>}
        <Button onClick={() => postpone(job)}>{t("bar.job.later")}</Button>
      </div>
    </section>
  );
}

/** Going on takes the mouse and the keyboard, so it is asked for as carefully as a confirmation. */
function Offer({ job }: { job: Job }) {
  const { by } = useArmed();
  const [sent, setSent] = useState(false);
  const go = (yes: boolean) => ({
    ...by(() => {
      if (sent) return;
      setSent(true);
      send({ type: "job.go", conversation: job.conversation, id: job.id, yes });
    }),
    ...(sent && { "aria-disabled": true }),
  });
  return (
    <section class="offer">
      {job.from && <small data-hint={whose(job)}>{whose(job)}</small>}
      <p>{t("bar.job.goOn", { then: job.then?.replace(/[。.！!？?]+$/, "") ?? "" })}</p>
      {job.from && <small>{t("bar.job.switches")}</small>}
      <div class="options">
        <Button {...go(false)}>{t("bar.job.notNow")}</Button>
        <Button look="primary" {...go(true)}>{t("bar.job.yes")}</Button>
      </div>
    </section>
  );
}

const ENDING_MS = 8000;   // longer than the core needs, whatever comes of it

function Running({ run }: { run: Run }) {
  const [ending, setEnding] = useState(false);
  useEffect(() => {
    if (!ending) return;
    const timer = setTimeout(() => setEnding(false), ENDING_MS);
    return () => clearTimeout(timer);
  }, [ending]);
  return (
    <div>
      <span class="what">{t("bar.run.running")}</span>
      <Elapsed from={run.startedAt} />
      <code data-hint={run.command}>{run.command}</code>
      <Button disabled={ending} aria-label={t("bar.run.endThis", { command: run.command })} onClick={() => (setEnding(true), send({ type: "run.end", id: run.id }))}>
        {ending ? t("bar.run.ending") : t("bar.run.end")}
      </Button>
    </div>
  );
}

/** One line of the panel's list. */
function Working({ job }: { job: Job }) {
  const [sent, setSent] = useState(false);
  const { conversation, id, title, state } = job;
  useEffect(() => setSent(false), [state]);
  const act = (type: "job.stop" | "job.resume") => () => {
    setSent(true);
    send({ type, conversation, id });
  };
  const idle = state === "left" || state === "offer";
  return (
    <div>
      {!idle && <Dot phase={state === "asking" ? "asking" : state === "queued" ? "paused" : "working"} />}
      <span class="job" data-hint={job.from ? t("bar.job.from", { title, from: job.from }) : title}>{state === "left" ? t("bar.job.left", { title }) : title}</span>
      {state !== "left" && <span class="now" data-hint={doing(job)}>{doing(job)}</span>}
      {!idle && state !== "queued" && <Elapsed from={job.startedAt} />}
      {state === "asking" && job.question && inquiry.value !== job && <Button onClick={() => answerTo(job)}>{t("bar.job.answer")}</Button>}
      {!idle && <Button disabled={sent} aria-label={t("bar.job.stopThis", { title })} onClick={act("job.stop")}>{sent ? t("bar.job.stopping") : t("common.stop")}</Button>}
      {state === "left" && <Button disabled={sent} aria-label={t("bar.job.resumeThis", { title })} data-hint={job.from && t("bar.job.switchesBack")} onClick={act("job.resume")}>{t("common.resume")}</Button>}
      {state === "left" && <Button look="quiet" icon={<X size={14} />} label={t("bar.job.drop", { title })} disabled={sent} onClick={act("job.stop")} />}
    </div>
  );
}

/** Reads out what a glance at the bar tells, but not every action. */
function Announcer() {
  const s = status.value;
  const text = confirms.value.length > 0 ? (confirms.value[0].draft ? "" : confirms.value[0].title)
    : inquiry.value ? inquiry.value.question
    : offer.value ? t("bar.job.goOn", { then: offer.value.then ?? "" })
    : s.phase === "asking" ? s.question && withoutLinks(s.question.text)
    : s.phase === "error" ? s.error?.text
    : s.phase === "paused" ? (s.pause?.why === "typing" ? "" : pauseText(s.pause))
    : s.phase === "done" && !fresh.value ? s.reply && withoutLinks(s.reply)
    : "";
  return <div class="unseen" role="status">{fresh.value ? text : t("bar.announced", { state: stateName(s), text: text ?? "" })}</div>;
}

const open = (tab: "history" | "memory" | "settings") => () => send({ type: "host.manager", page: { tab } });

function Panel() {
  const c = conversation.value;
  const s = status.value;
  const items = c?.items ?? [];
  // Of those that were left only what belongs here. A new conversation, as the app opens with, tells of them all.
  const behind = [...live.value, ...jobs.value.filter((j) => (j.state === "offer" && j !== offer.value) || (j.state === "left" && (items.length === 0 || j.conversation === c?.id)))];
  const pick = async () => {
    const path = await request("host.pick-folder", {});
    if (path) send({ type: "workspace", path });
  };
  return (
    <section class="panel" aria-label={t("bar.panel.title")}>
      <header>
        <Button look="quiet" class="workspace" data-hint={c?.workspace ? t("bar.panel.workspace", { workspace: c.workspace }) : t("bar.panel.workspaceNone")} onClick={pick}
          icon={c?.workspace ? <FolderOpen size={15} /> : <Folder size={15} />}>
          <span>{c?.workspace ? c.workspace.split(/[\\/]/).filter(Boolean).at(-1) : t("bar.panel.workspacePick")}</span>
        </Button>
        {c?.workspace && <Button look="quiet" icon={<X size={14} />} label={t("bar.panel.workspaceDrop")} onClick={() => send({ type: "workspace", path: null })} />}
        <span class="space" />
        <Button look="quiet" icon={<SquarePen size={15} />} label={free.value ? t("common.newChat") : t("bar.panel.stopFirst")}
          disabled={!free.value || items.length === 0} onClick={() => send({ type: "conversation.new" })} />
        <Button look="quiet" icon={<MessagesSquare size={15} />} label={t("bar.panel.chats")} onClick={open("history")} />
        <Button look="quiet" icon={<BookOpen size={15} />} label={t("tabs.memory")} onClick={open("memory")} />
        <Button look="quiet" icon={<Settings2 size={15} />} label={t("tabs.settings")} onClick={open("settings")} />
      </header>
      {(behind.length > 0 || runs.value.length > 0) && (
        <div class="runs" role="group" aria-label={t("bar.panel.background")}>
          {behind.map((j) => <Working key={`${j.conversation} ${j.id}`} job={j} />)}
          {runs.value.map((r) => <Running key={r.id} run={r} />)}
        </div>
      )}
      {items.length === 0
        ? <p class="hint">{t("bar.panel.empty")}</p>
        : <Log items={items} conversation={c!.id} doing={s.phase === "working" ? s.action : undefined} follow />}
      {!fresh.value && <Figures />}
    </section>
  );
}

// ---------- the optional figures ----------

function Figures() {
  const { step, target, tps, tokens, startedAt, endedAt } = status.value;
  const { show } = settings.value!.bar;
  const figures = [
    show.step && step && <span key="step" data-hint={step.title}>{t("bar.step", { at: step.index, of: step.total })}</span>,
    show.target && target && <span key="target" class="target" data-hint={target.title}>{target.title}</span>,
    show.tps && tps !== undefined && <span key="tps" data-hint={t("bar.tpsHint")}>{tps} tok/s</span>,
    show.elapsed && startedAt && <Elapsed key="elapsed" from={startedAt} to={endedAt} />,
    show.tokens && tokens && (
      <span key="tokens" data-hint={t("bar.tokensHint", { input: count(tokens.input), output: count(tokens.output) })}>
        {t(tokens.cachedOf ? "bar.tokensCached" : "bar.tokens", { n: amount(tokens.input + tokens.output), share: share(tokens.cached ?? 0, tokens.cachedOf ?? 0) })}
      </span>
    ),
  ].filter(Boolean);
  return figures.length > 0 ? <footer>{figures}</footer> : null;
}

function Elapsed({ from, to }: { from: number; to?: number }) {
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    if (to) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [to]);
  const s = Math.max(0, Math.round(((to ?? now) - from) / 1000));
  return <span data-hint={t("bar.elapsedHint")}>{Math.floor(s / 60)}:{String(s % 60).padStart(2, "0")}</span>;
}
