// What a step of the core did, by its words. They are in the language of the interface, and those of an earlier task may be
// in the other one. The names of buttons are those of Windows, whose language may be another again.

/** How many numbers a step of the example added. */
export const added = (step: string) =>
  /^(点击|Click )“(加|Plus)/.test(step) ? 1 : /^(输入|Type )/.test(step) ? step.split("+").length - 1 : 0;

/** It typed more than is told. */
export const cutShort = (step: string) => /^(输入|Type ).*…”$/.test(step);

/** It waited, for the user to click in the lesson. */
export const waited = (step: string) => /^(等|Wait)/.test(step);
