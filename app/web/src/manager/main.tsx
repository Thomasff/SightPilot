import { signal } from "@preact/signals";
import { BookOpen, GraduationCap, MessagesSquare, Settings2 } from "lucide-preact";
import { render } from "preact";
import { HistoryPage } from "../history";
import { onEvent, proposals, settings, updates } from "../link";
import { MemoryPage } from "../memory";
import type { Page } from "../protocol";
import { SettingsPage } from "../settings";
import { SkillsPage } from "../skills";
import "../ui";
import { Welcome } from "../welcome";
import { TryIt } from "../welcome/TryIt";
import "./manager.css";

const TABS = [
  { tab: "history", name: "对话", Icon: MessagesSquare },
  { tab: "memory", name: "记忆与规则", Icon: BookOpen },
  { tab: "skills", name: "Skill", Icon: GraduationCap },
  { tab: "settings", name: "设置", Icon: Settings2 },
] as const;

const hash = location.hash.slice(1);
const page = signal<Page>({ tab: TABS.find((t) => t.tab === hash)?.tab ?? "history" });
onEvent((e) => {
  if (e.type === "host.page") page.value = e.page;
});

function Manager() {
  if (!settings.value) return null;
  if (!settings.value.welcomed) return <Welcome />;
  if (["try", "say"].includes(settings.value.tour)) return <TryIt />;
  const tab = { proposals: "memory", key: "settings" }[page.value.tab as string] ?? page.value.tab;
  return (
    <div class="manager">
      <nav class="tabs" role="tablist">
        {TABS.map((t) => (
          <button key={t.tab} type="button" role="tab" aria-selected={t.tab === tab} onClick={() => (page.value = { tab: t.tab })}>
            <t.Icon size={16} />
            {t.name}
            {t.tab === "memory" && proposals.value > 0 && <span class="count" data-hint={`${proposals.value} 条待确认`}>{proposals.value}</span>}
            {t.tab === "settings" && updates.value?.latest && <span class="new" role="img" aria-label="有新版本" data-hint="有新版本" />}
          </button>
        ))}
      </nav>
      <main>
        {tab === "history" ? <HistoryPage first={page.value.conversation} /> : tab === "memory" ? <MemoryPage page={page.value} /> : tab === "skills" ? <SkillsPage /> : <SettingsPage page={page.value} />}
      </main>
    </div>
  );
}

render(<Manager />, document.getElementById("app")!);
