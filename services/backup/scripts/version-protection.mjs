import { errorLabel } from "../lib/s3.mjs";

/** What the store said, including whether it explicitly denied every requested version deletion. */
export async function storageAnswer(action, versions = []) {
  try {
    const { Errors = [] } = await action();
    if (!Errors.length) return { accepted: true, refused: false, detail: "accepted" };
    const refused = versions.length > 0 && versions.every((version) => Errors.some((error) =>
      error.Code === "AccessDenied" && error.Key === version.Key &&
      (error.VersionId === undefined || error.VersionId === version.VersionId)));
    return { accepted: false, refused, detail: `errors: ${[...new Set(Errors.map((error) => error.Code))].join(", ")}` };
  } catch (error) {
    const refused = error?.$metadata?.httpStatusCode === 403 && (error.Code ?? error.name) === "AccessDenied";
    return { accepted: false, refused, detail: errorLabel(error) };
  }
}
