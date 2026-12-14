/** Returns true only when an existing authenticated session resumes into the foreground. */
export function shouldReconnectOnResume(previousState: string, nextState: string, hasSession: boolean): boolean {
  return previousState !== "active" && nextState === "active" && hasSession;
}
