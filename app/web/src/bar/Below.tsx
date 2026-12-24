import { BookOpen, Folder, FolderOpen, MessagesSquare, Settings2, SquarePen, X } from "lucide-preact";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Confirms } from "../confirm";
import { Changes, Log } from "../history";
import { confirms, conversation, jobs, proposals, request, runs, send, settings, status } from "../link";
import type { Job, Run } from "../protocol";
import { Button, Dot, Markdown } from "../ui";
import { useArmed } from "../ui/armed";
import { withoutHalfLink, withoutLinks } from "../ui/files";
import { amount, share } from "../ui/numbers";
import {
  answer, answering, answerTo, broken, doing, explaining, foldAnswer, free, fresh, inquiry, listenAlways, live, offer, offering, over, panelOpen, postpone, results, running, say, saying,
} from "./state";
import { pauseText, stateName } from "./Capsule";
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
          {s.error.kind === "key" && <Button onClick={() => send({ type: "host.manager", page: { tab: "key" } })}>去设置</Button>}
          {s.error.canRetry && <Button look="primary" onClick={() => send({ type: "retry" })}>重试</Button>}
        </section>
      )}
      {broken.value && (
        <section class="error">
          <p>程序中途断了，这件事没做完</p>
          <Button look="primary" onClick={() => send({ type: "job.resume", conversation: broken.value!.conversation, id: broken.value!.id })}>接着做</Button>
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
      {explaining.value && (
        <section class="question">
          <p>打开后会一直听，不用按键就能说。旁人的话也可能转成文字发到云端。</p>
          <div class="options">
            <Button look="primary" onClick={() => listenAlways(true)}>打开</Button>
            <Button onClick={() => (explaining.value = false)}>先不用</Button>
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
      <Tour />
      <Hinted />
      {panelOpen.value && <Panel />}
      {offer.value && <Offer key={`${offer.value.conversation} ${offer.value.id}`} job={offer.value} />}
      {offering.value && (
        <section class="proposals">
          <Button look="quiet" icon={<BookOpen size={15} />} onClick={() => send({ type: "host.manager", page: { tab: "proposals" } })}>
            有 {proposals.value} 条想记住，去看看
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
      {!over.value && <Button look="quiet" icon={<X size={14} />} label="收起这段回答" onClick={foldAnswer} />}
    </section>
  );
}

/** Which work this is about, and whose. */
const whose = (j: Job) => `后台的工作：${j.title}${j.from ? ` · 来自对话“${j.from}”` : ""}`;

function Inquiry({ job }: { job: Job }) {
  return (
    <section class="question">
      <small data-hint={whose(job)}>{whose(job)}</small>
      <p>{job.question}</p>
      <div class="options">
        {!answering.value && <Button onClick={() => answerTo(job)}>回答</Button>}
        <Button onClick={() => postpone(job)}>先不答</Button>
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
      <p>要接着{job.then?.replace(/[。.！!？?]+$/, "")}吗？</p>
      {job.from && <small>点“继续”会切回那个对话。</small>}
      <div class="options">
        <Button {...go(false)}>先不用</Button>
        <Button look="primary" {...go(true)}>继续</Button>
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
      <span class="what">命令还在运行</span>
      <Elapsed from={run.startedAt} />
      <code data-hint={run.command}>{run.command}</code>
      <Button disabled={ending} aria-label={`结束命令 ${run.command}`} onClick={() => (setEnding(true), send({ type: "run.end", id: run.id }))}>
        {ending ? "正在结束" : "结束命令"}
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
      <span class="job" data-hint={job.from ? `${title}\n来自对话“${job.from}”` : title}>{state === "left" ? `上次没做完：${title}` : title}</span>
      {state !== "left" && <span class="now" data-hint={doing(job)}>{doing(job)}</span>}
      {!idle && state !== "queued" && <Elapsed from={job.startedAt} />}
      {state === "asking" && job.question && inquiry.value !== job && <Button onClick={() => answerTo(job)}>回答</Button>}
      {!idle && <Button disabled={sent} aria-label={`停止 ${title}`} onClick={act("job.stop")}>{sent ? "正在停止" : "停止"}</Button>}
      {state === "left" && <Button disabled={sent} aria-label={`接着做 ${title}`} data-hint={job.from && "会切回那个对话"} onClick={act("job.resume")}>接着做</Button>}
      {state === "left" && <Button look="quiet" icon={<X size={14} />} label={`不做了：${title}`} disabled={sent} onClick={act("job.stop")} />}
    </div>
  );
}

/** Reads out what a glance at the bar tells, but not every action. */
function Announcer() {
  const s = status.value;
  const text = confirms.value.length > 0 ? (confirms.value[0].draft ? "" : confirms.value[0].title)
    : inquiry.value ? inquiry.value.question
    : offer.value ? `要接着${offer.value.then}吗？`
    : s.phase === "asking" ? s.question && withoutLinks(s.question.text)
    : s.phase === "error" ? s.error?.text
    : s.phase === "paused" ? (s.pause?.why === "typing" ? "" : pauseText(s.pause))
    : s.phase === "done" && !fresh.value ? s.reply && withoutLinks(s.reply)
    : "";
  return <div class="unseen" role="status">{fresh.value ? text : `${stateName(s)}。${text ?? ""}`}</div>;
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
    <section class="panel" aria-label="当前对话">
      <header>
        <Button look="quiet" class="workspace" data-hint={c?.workspace ? `工作区：${c.workspace}\n新文件默认放在这里，点击更换` : "新文件默认放在哪里"} onClick={pick}
          icon={c?.workspace ? <FolderOpen size={15} /> : <Folder size={15} />}>
          <span>{c?.workspace ? c.workspace.split(/[\\/]/).filter(Boolean).at(-1) : "选择工作区"}</span>
        </Button>
        {c?.workspace && <Button look="quiet" icon={<X size={14} />} label="不用工作区" onClick={() => send({ type: "workspace", path: null })} />}
        <span class="space" />
        <Button look="quiet" icon={<SquarePen size={15} />} label={free.value ? "新对话" : "先停止任务，再开新对话"}
          disabled={!free.value || items.length === 0} onClick={() => send({ type: "conversation.new" })} />
        <Button look="quiet" icon={<MessagesSquare size={15} />} label="所有对话" onClick={open("history")} />
        <Button look="quiet" icon={<BookOpen size={15} />} label="记忆与规则" onClick={open("memory")} />
        <Button look="quiet" icon={<Settings2 size={15} />} label="设置" onClick={open("settings")} />
      </header>
      {(behind.length > 0 || runs.value.length > 0) && (
        <div class="runs" role="group" aria-label="后台">
          {behind.map((j) => <Working key={`${j.conversation} ${j.id}`} job={j} />)}
          {runs.value.map((r) => <Running key={r.id} run={r} />)}
        </div>
      )}
      {items.length === 0
        ? <p class="hint">还没有内容。说过的话和做过的步骤会列在这里，只存在本机。</p>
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
    show.step && step && <span key="step" data-hint={step.title}>第 {step.index}/{step.total} 步</span>,
    show.target && target && <span key="target" class="target" data-hint={target.title}>{target.title}</span>,
    show.tps && tps !== undefined && <span key="tps" data-hint="每秒生成的 token">{tps} tok/s</span>,
    show.elapsed && startedAt && <Elapsed key="elapsed" from={startedAt} to={endedAt} />,
    show.tokens && tokens && (
      <span key="tokens" data-hint={`输入 ${tokens.input.toLocaleString()}，输出 ${tokens.output.toLocaleString()} token`}>
        {amount(tokens.input + tokens.output)} token{tokens.cachedOf ? ` · 命中 ${share(tokens.cached ?? 0, tokens.cachedOf)}` : ""}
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
  return <span data-hint="已用时间">{Math.floor(s / 60)}:{String(s % 60).padStart(2, "0")}</span>;
}
