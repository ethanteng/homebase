## Review guidelines
- Filesystem: hosts can be case-insensitive (macOS) or case-sensitive; compare
  and authorize paths with the right sensitivity. Reject symlinks in every path
  component, bound names by encoded byte length, and handle folders that
  disappear during enumeration.
- Mail sync: a message's identity survives rebuilds and moves (Message-ID, Gmail
  thread ID), pending actions are resolved against locations earlier actions
  changed, and Trash/Spam membership is checked per provider (Gmail, Proton).
- Installer and host scripts: every failure path after a change rolls that change
  back (service, permissions, ACLs, ownership, created targets), and nothing
  touches files it did not create.
- Backup and restore: validate the whole set before moving anything, take the
  maintenance lock before choosing a snapshot, and never lose a one-time password
  or recovery secret to a dismissed dialog or a slow response.
- Uploads: reserve space across concurrent requests, confirm final placement
  before reporting success, and keep long uploads out of abandoned-upload cleanup.
- App Store submissions: privacy manifest and declared API use match the code.
