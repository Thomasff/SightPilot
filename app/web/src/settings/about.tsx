import { signal } from "@preact/signals";
import { useState } from "preact/hooks";
import { gauge, progress } from "../download";
import { onEvent, request, send, settings, update, updates } from "../link";
import { t } from "../text";
import { bytes, clock, date } from "../text/format";
import { Button, Markdown, Marble, Progress } from "../ui";
import { useSeconds } from "../ui/seconds";
import { Aside, Group, Row, Toggle } from "./parts";
import { notice, save } from "./save";

const AUTHOR = "https://github.com/Thomasff";
const MAIL = "thomasstt@163.com";

/** Kept while the user looks at another page: a check can take a while. */
const check = signal<{ busy: boolean; problem?: string }>({ busy: false });

async function look() {
  check.value = { busy: true };
  try {
    await request("updates.check", {});
    check.value = { busy: false };
  } catch (e) {
    check.value = { busy: false, problem: (e as Error).message };
  }
}

async function open(url: string) {
  try {
    await request("host.open", { url });
    notice.value = null;
  } catch (e) {
    notice.value = { text: (e as Error).message, bad: true };
  }
}

const meter = gauge();
onEvent((e) => {
  if (e.type === "update") meter.saw(e.state === "downloading", e.got);
});

/** What there is to do about the new version, and how far that is. */
function NewVersion() {
  const { repo, latest, installs } = updates.value!;
  const { version, notes, size } = latest!;
  const now = installs ? update.value : null;
  const seconds = useSeconds(now?.until);
  const browse = (look?: "primary" | "quiet") => (
    <Button look={look} onClick={() => void open(`https://github.com/${repo}/releases/latest`)}>{t(now ? "about.browser" : "about.download")}</Button>
  );
  const install = (text: string) => <Button look="primary" onClick={() => send({ type: "update.install" })}>{text}</Button>;
  const ask = size ? t("about.getAboutSize", { size: bytes(size) }) : t("about.getAbout");
  const how = !now ? t("about.newAbout")
    : now.state === "downloading" ? t("about.getting", { progress: progress(now.got, now.total, meter.speed.value) })
    : now.state === "checking" ? t("about.checkingFile")
    : now.state === "waiting" ? now.problem ?? t("about.waiting")
    : now.state === "counting" ? t("about.counting", { seconds: seconds ?? 0 })
    : now.state === "installing" ? t("about.installing")
    : now.state === "failed" ? <span class="bad">{now.problem}</span> : ask;
  return (
    <Row title={t("about.new", { version })} about={<span class="standing">{how}</span>}>
      {!now ? browse("primary")
        : now.state === "none" || now.state === "done" ? install(t("about.get"))
        : now.state === "failed" ? <>{browse("quiet")}{install(t("common.retry"))}</>
        : now.state === "installing" ? null
        : <Button onClick={() => send({ type: "update.cancel" })}>{t("common.cancel")}</Button>}
      {now && ["downloading", "checking"].includes(now.state) && <Progress at={now.got / now.total} />}
      {notes && <div class="notes"><Markdown text={notes} /></div>}
    </Row>
  );
}

/** The new version, what there is to say to the author, and who that is. */
export function AboutSection() {
  const { version, system, repo, checkedAt, latest } = updates.value!;
  const { busy, problem } = check.value;
  const subject = t("about.subject", { version });
  // Mail programs want both characters at the end of a line.
  const start = t("about.start", { version, system }).replaceAll("\n", "\r\n");
  const filled = (names: [string, string]) => `?${names[0]}=${encodeURIComponent(subject)}&${names[1]}=${encodeURIComponent(start)}`;
  return (
    <>
      <header class="me">
        <Marble size={84} />
        <h2>SightPilot</h2>
        <p class="faint">{t("about.version", { version })}</p>
      </header>
      <Group>
        <Row title={t("about.updates")} about={
          <span role="status">
            {busy ? t("about.checking") : problem ? <span class="bad">{problem}</span>
              : checkedAt === null ? t("about.neverChecked") : t(latest ? "about.checkedNew" : "about.checkedLatest", { when: day(checkedAt) })}
          </span>}>
          <Button disabled={busy} onClick={() => void look()}>{t("about.check")}</Button>
        </Row>
        {latest && <NewVersion />}
        <Toggle title={t("about.auto")} about={t("about.autoAbout")} on={settings.value!.updates.auto}
          onChange={(auto) => void save({ updates: { auto } })} />
        <Row title={t("tour.title")} about={t("about.tourAbout")}>
          <Button onClick={() => void save({ tour: "try", hints: [] })}>{t("about.tourAgain")}</Button>
        </Row>
      </Group>

      <Group title={t("about.feedback")}>
        <Row title="GitHub" about={t("about.issueAbout")}>
          <Button onClick={() => void open(`https://github.com/${repo}/issues/new${filled(["title", "body"])}`)}>{t("about.issue")}</Button>
        </Row>
        <Row title={t("about.mail")} about={<span class="path">{MAIL}</span>}>
          <Copy text={MAIL} label={t("about.copyMail")} />
          <Button onClick={() => void open(`mailto:${MAIL}${filled(["subject", "body"])}`)}>{t("about.write")}</Button>
        </Row>
      </Group>
      <Aside more={
        <>
          <p>{t("about.filled", { system })}</p>
          <Copy text={start} label={t("about.copyStart")} />
        </>
      }>{t("about.shots")}</Aside>

      <Group title={t("about.author")}>
        <div class="row">
          <GitHubMark />
          <div class="what">Thomasff<small class="path">{AUTHOR.replace("https://", "")}</small></div>
          <Button onClick={() => void open(AUTHOR)}>{t("about.gitHub")}</Button>
        </div>
      </Group>
    </>
  );
}

/** GitHub's own mark; the icon set has no brands. */
function GitHubMark() {
  return (
    <svg width="28" height="28" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true">
      <path d="M8 0c4.42 0 8 3.58 8 8a8.013 8.013 0 0 1-5.45 7.59c-.4.08-.55-.17-.55-.38 0-.27.01-1.13.01-2.2 0-.75-.25-1.23-.54-1.48 1.78-.2 3.65-.88 3.65-3.95 0-.88-.31-1.59-.82-2.15.08-.2.36-1.02-.08-2.12 0 0-.67-.22-2.2.82-.64-.18-1.32-.27-2-.27-.68 0-1.36.09-2 .27-1.53-1.03-2.2-.82-2.2-.82-.44 1.1-.16 1.92-.08 2.12-.51.56-.82 1.28-.82 2.15 0 3.06 1.86 3.75 3.64 3.95-.23.2-.44.55-.51 1.07-.46.21-1.61.55-2.33-.66-.15-.24-.6-.83-1.23-.82-.67.01-.27.38.01.53.34.19.73.9.82 1.13.16.45.68 1.31 2.69.94 0 .67.01 1.3.01 1.49 0 .21-.15.45-.55.38A7.995 7.995 0 0 1 0 8c0-4.42 3.58-8 8-8Z" />
    </svg>
  );
}

function Copy({ text, label }: { text: string; label: string }) {
  const [done, setDone] = useState(false);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setDone(true);
      setTimeout(() => setDone(false), 1500);
    } catch {
      notice.value = { text: t("about.notCopied"), bad: true };
    }
  };
  return <Button onClick={() => void copy()}>{done ? t("about.copied") : label}</Button>;
}

function day(at: number) {
  const d = new Date(at);
  return d.toDateString() === new Date().toDateString() ? t("about.today", { time: clock(d) })
    : t("about.onDay", { day: date(d, { month: "short", day: "numeric" }), time: clock(d) });
}
