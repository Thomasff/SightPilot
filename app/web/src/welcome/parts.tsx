import { Button } from "../ui";

export const Hello = () => <p class="hello">你好</p>;

/** Comes last, so that it is not pressed before what it skips is there to read. */
export function Skip(p: { disabled?: boolean; onClick: () => void }) {
  return <Button look="quiet" class="skip" {...p}>跳过</Button>;
}
