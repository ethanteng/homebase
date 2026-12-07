#!/usr/bin/env bash
# Runs a CI run's jobs again when GitHub never started them, so that main still publishes the Mac app.
#
# Sometimes GitHub can't find one of its macOS machines for a job. It keeps trying for twenty minutes
# or so, then gives up, and the job ends "cancelled" with no steps and this annotation:
#
#   The job was not acquired by Runner of type hosted even after multiple attempts
#
# None of our code ran, so nothing of ours failed. But "publish Mac app" needs every check and both
# apps, so the mac-latest release stays on an older build. From 30 November 2026 this hit two pushes
# to main in a row (check on macOS, the Apple silicon app, TestFlight). .github/workflows/rerun-unplaced.yml
# runs this script after a run on main fails. It re-runs the failed jobs, and with them publishing,
# only when both of these hold:
#
# - Every job that failed or was cancelled is one GitHub never started. A job that ran and failed
#   needs somebody to look at it, so nothing gets re-run along with it.
# - No newer push to main has a run of its own. Once one does, that run builds and publishes. A
#   re-run of this one would wait behind it in CI's concurrency group, where it would cancel any newer
#   run already waiting there. A push that changed only the website has no CI run (ci.yml leaves it to
#   website.yml), so main moving on by one of those still leaves this run's app the newest.
#
#   scripts/rerun-unplaced-jobs.sh <run id> [--dry-run]
#
# GH_REPO names the repository (owner/name). GH_TOKEN needs actions: write to re-run and
# checks: read to see why a job ended. --dry-run says what it would do and does nothing.
set -euo pipefail

usage='usage: scripts/rerun-unplaced-jobs.sh <run id> [--dry-run]'
run="${1:?$usage}"
dry_run=false
case "${2:-}" in
  '') ;;
  --dry-run) dry_run=true ;;
  *) echo "$usage" >&2; exit 2 ;;
esac
repo="${GH_REPO:?GH_REPO names the repository, as owner/name}"

unplaced='The job was not acquired by Runner of type hosted'

IFS=$'\t' read -r sha branch workflow number < <(gh api "repos/$repo/actions/runs/$run" \
  --jq '[.head_sha, .head_branch, .workflow_id, .run_number] | @tsv')

# The jobs of the run's latest attempt that didn't succeed, sorted into those GitHub never started and
# those that ran. A job's ID is also its check run's, which carries the annotation.
never_started=()
ran=()
while IFS=$'\t' read -r id name; do
  # Read whole before searching, so grep -q stopping early can't fail the pipe.
  messages="$(gh api "repos/$repo/check-runs/$id/annotations" --jq '.[].message')"
  if grep -qF -- "$unplaced" <<<"$messages"; then
    never_started+=("$name")
  else
    ran+=("$name")
  fi
done < <(gh api --paginate "repos/$repo/actions/runs/$run/jobs?per_page=100" \
  --jq '.jobs[] | select(.conclusion == "failure" or .conclusion == "cancelled" or .conclusion == "timed_out") | [.id, .name] | @tsv')

if (( ${#never_started[@]} == 0 )); then
  echo "Run $run has no job GitHub didn't start, so there's nothing to re-run."
  exit 0
fi
echo "GitHub never started these jobs of run $run (${sha::7} on $branch):"
printf '  %s\n' "${never_started[@]}"

if (( ${#ran[@]} > 0 )); then
  echo "::notice::Not re-running run $run: these jobs ran and failed, and need looking at: $(printf '%s, ' "${ran[@]}" | sed 's/, $//')."
  exit 0
fi

# Runs are listed newest first, and a run's number is never reused or changed by a re-run.
newer="$(gh api "repos/$repo/actions/workflows/$workflow/runs?branch=$branch&event=push&per_page=20" \
  --jq "[.workflow_runs[] | select(.run_number > $number)] | first | .head_sha // empty")"
if [[ -n "$newer" ]]; then
  echo "::notice::Not re-running run $run: $branch has moved on from ${sha::7} to ${newer::7}, whose own run builds and publishes."
  exit 0
fi

if $dry_run; then
  echo "Would re-run the failed jobs of run $run, and the jobs that need them."
  exit 0
fi
gh run rerun "$run" --failed --repo "$repo"
echo "Re-running the failed jobs of run $run, and the jobs that need them."
