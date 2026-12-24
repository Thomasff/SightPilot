import { signal } from "@preact/signals";
import { useState } from "preact/hooks";
import { request, settings, updates } from "../link";
import { Button, Markdown, Marble } from "../ui";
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

/** The new version, what there is to say to the author, and who that is. */
export function AboutSection() {
  const { version, system, repo, checkedAt, latest } = updates.value!;
  const { busy, problem } = check.value;
  const subject = `SightPilot ${version} 反馈`;
  // Mail programs want both characters at the end of a line.
  const start = `软件：SightPilot ${version}\r\n系统：${system}\r\n\r\n问题或建议：\r\n\r\n怎么出现的：\r\n`;
  const filled = (names: [string, string]) => `?${names[0]}=${encodeURIComponent(subject)}&${names[1]}=${encodeURIComponent(start)}`;
  return (
    <>
      <header class="me">
        <Marble size={84} />
        <h2>SightPilot</h2>
        <p class="faint">版本 {version}</p>
      </header>
      <Group>
        <Row title="更新" about={
          <span role="status">
            {busy ? "正在检查…" : problem ? <span class="bad">{problem}</span>
              : checkedAt === null ? "还没有检查过更新" : `${latest ? "有新版本" : "已是最新版本"} · ${day(checkedAt)}检查过`}
          </span>}>
          <Button disabled={busy} onClick={() => void look()}>检查更新</Button>
        </Row>
        {latest && (
          <Row title={`新版本 ${latest.version}`} about="在浏览器里打开下载页，下载后自己安装">
            <Button look="primary" onClick={() => void open(`https://github.com/${repo}/releases/latest`)}>去下载</Button>
            {latest.notes && <div class="notes"><Markdown text={latest.notes} /></div>}
          </Row>
        )}
        <Toggle title="自动检查更新" about="每天一次。有新版本时只在“设置”旁边显示一个点，不弹窗" on={settings.value!.updates.auto}
          onChange={(auto) => void save({ updates: { auto } })} />
        <Row title="首次引导" about="约一分半，带你让它做一件小事">
          <Button onClick={() => void save({ tour: "try", hints: [] })}>再看一遍</Button>
        </Row>
      </Group>

      <Group title="反馈">
        <Row title="GitHub" about="需要 GitHub 账号，别人也能看到你写的内容">
          <Button onClick={() => void open(`https://github.com/${repo}/issues/new${filled(["title", "body"])}`)}>去反馈</Button>
        </Row>
        <Row title="邮件" about={<span class="path">{MAIL}</span>}>
          <Copy text={MAIL} label="复制邮箱" />
          <Button onClick={() => void open(`mailto:${MAIL}${filled(["subject", "body"])}`)}>写邮件</Button>
        </Row>
      </Group>
      <Aside more={
        <>
          <p>点“写邮件”或“去反馈”时，软件和系统的版本（{system}）已经写好，发送前可以改。用网页邮箱的话，复制邮箱和反馈开头，再贴过去。</p>
          <Copy text={start} label="复制反馈开头" />
        </>
      }>SightPilot 的窗口拍不进截图，界面上的问题请用文字说明，或者用手机拍一张。</Aside>

      <Group title="作者">
        <div class="row">
          <GitHubMark />
          <div class="what">Thomasff<small class="path">{AUTHOR.replace("https://", "")}</small></div>
          <Button onClick={() => void open(AUTHOR)}>打开 GitHub</Button>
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
      notice.value = { text: "没有复制成功，请再试一次。", bad: true };
    }
  };
  return <Button onClick={() => void copy()}>{done ? "已复制" : label}</Button>;
}

function day(at: number) {
  const d = new Date(at);
  const time = d.toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit" });
  return d.toDateString() === new Date().toDateString() ? `今天 ${time} ` : `${d.toLocaleDateString("zh-CN", { month: "long", day: "numeric" })} ${time} `;
}
