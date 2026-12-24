import { ChevronRight, FileMinus, FilePen, FilePlus } from "lucide-preact";
import { useEffect, useState } from "preact/hooks";
import { request } from "../link";
import type { DiffLine, FileChange } from "../protocol";
import { Button, Diff, Fold } from "../ui";
import { useArmed } from "../ui/armed";
import "./changes.css";

const MANY = 3;

const OPS = {
  changed: { name: "", Icon: FilePen },
  new: { name: "新建", Icon: FilePlus },
  deleted: { name: "删除", Icon: FileMinus },
};

/** The files something changed, each to be looked at and put back. More than a few are folded at first. */
export function Changes({ conversation, files }: { conversation: string; files: FileChange[] }) {
  const [open, setOpen] = useState(files.length <= MANY);
  return (
    <div class="changes">
      {files.length > MANY && (
        <button type="button" class="fold" aria-expanded={open} onClick={() => setOpen(!open)}>
          <FilePen size={15} aria-hidden="true" />改了 {files.length} 个文件<ChevronRight size={14} class="turn" aria-hidden="true" />
        </button>
      )}
      <Fold open={open}><ul>{files.map((f) => <Change key={f.id} conversation={conversation} file={f} name={shortest(f.path, files)} />)}</ul></Fold>
    </div>
  );
}

const parts = (path: string) => path.split(/[\\/]/).filter(Boolean);

/** The file's name, with its folder where another one is called the same. */
function shortest(path: string, all: FileChange[]) {
  const name = (p: string) => parts(p).at(-1)!.toLowerCase();
  const twice = all.some((f) => f.path.toLowerCase() !== path.toLowerCase() && name(f.path) === name(path));
  return parts(path).slice(twice ? -2 : -1).join("\\");
}

function Change({ conversation, file, name }: { conversation: string; file: FileChange; name: string }) {
  const [state, setState] = useState(file.state);
  const [touched, setTouched] = useState<"restore" | "redo">();
  const [shown, setShown] = useState<{ since: boolean; lines: DiffLine[] }>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  // The next button comes up where the last one was pressed.
  const { by } = useArmed(true, `${state} ${touched}`);
  useEffect(() => {
    setState(file.state);
    setTouched(undefined);
  }, [file.state]);

  const ask = async (work: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (e) {
      setProblem((e as Error).message);
    }
    setBusy(false);
  };
  const args = { conversation, id: file.id };
  const look = (since: boolean) => {
    if (shown?.since === since) return setShown(undefined);
    void ask(async () => setShown({ since, lines: await request("file.diff", { ...args, since }) }));
  };
  const change = (how: "restore" | "redo", force?: true) => ask(async () => {
    const r = await (how === "redo" ? request("file.redo", args) : request("file.restore", { ...args, force }));
    setState(r.state);
    setTouched(r.touched ? how : undefined);
    if (!r.touched) setShown(undefined);
  });
  const looking = (since: boolean) => ({ "aria-expanded": shown?.since === since, onClick: () => look(since) });

  const { name: op, Icon } = OPS[file.op];
  const there = state === "restored" ? file.op !== "new" : file.op !== "deleted";
  return (
    <li class={state}>
      <div class="file">
        <Icon size={14} aria-hidden="true" />
        {there
          ? <a class="name" role="link" tabIndex={0} data-path={file.path} data-hint={file.path}>{name}</a>
          : <span class="name" data-hint={file.path}>{name}</span>}
        {state === "restored" ? <span class="tag">已撤回</span> : op && <span class="tag">{op}</span>}
        <span class="space" />
        {touched !== "restore" && (
          <>
            <Button look="quiet" aria-label={`看 ${name} 的改动`} {...looking(false)}>看改动</Button>
            {state === "changed"
              ? <Button {...by(() => void change("restore"))} aria-label={`撤回对 ${name} 的改动`}>撤回</Button>
              : <Button {...by(() => void change("redo"))} aria-label={`恢复对 ${name} 的改动`}>恢复改动</Button>}
          </>
        )}
      </div>
      {touched === "restore" && (
        <div class="touched">
          <p>这个文件后来又改过，撤回会丢掉后来的改动。</p>
          <Button look="quiet" {...looking(true)}>看区别</Button>
          <Button look="danger" {...by(() => void change("restore", true))}>仍要撤回</Button>
          <Button look="quiet" onClick={() => (setTouched(undefined), setShown(undefined))}>不撤回</Button>
        </div>
      )}
      {touched === "redo" && <p class="problem">撤回后这个文件又改过，没有恢复。</p>}
      {problem && <p class="problem" role="alert">{problem}</p>}
      <Fold open={!!shown}>{shown && (shown.lines.length > 0 ? <Diff lines={shown.lines} /> : <p class="none">没有区别</p>)}</Fold>
    </li>
  );
}
