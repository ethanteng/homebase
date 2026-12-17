/** How long a request has, and how many more of its characters each further second lets through, for a slow connection. */
const PATIENCE = 30_000;
const SLOWEST = 8;

/**
 * A request that gives up in the end, so that a connection that died without saying so is tried again.
 *
 * @param size How much there is to send or read, in characters or bytes. Infinity, when there's no knowing, never gives up.
 */
export async function within<T>(size: number, work: (signal: AbortSignal) => Promise<T>): Promise<T> {
  const controller = new AbortController();
  if (size === Infinity) return work(controller.signal);
  let timer = 0;
  // Given up on here even where whatever is asked doesn't listen for it.
  const enough = new Promise<never>((_, refuse) => {
    timer = window.setTimeout(() => {
      controller.abort();
      refuse(new Error("Uncloud didn’t answer."));
    }, PATIENCE + size / SLOWEST);
  });
  try {
    return await Promise.race([work(controller.signal), enough]);
  } finally {
    window.clearTimeout(timer);
  }
}

/** Whichever is first: the work, or so long. Says whether it was the work. */
export async function inTime(work: Promise<unknown>, most: number): Promise<boolean> {
  let timer = 0;
  const enough = new Promise<boolean>((resolve) => {
    timer = window.setTimeout(() => resolve(false), most);
  });
  const done = await Promise.race([work.then(() => true), enough]);
  window.clearTimeout(timer);
  return done;
}
