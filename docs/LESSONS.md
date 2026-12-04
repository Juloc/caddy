# Lessons

What went wrong in this app, so it happens once (DOC-06, C-19). Read the base's `base/LESSONS.md` too.

- **A test proxy on the staging issuer ordered certificates for every real name** (2026-12-01, the trial of 1.0). Why: Caddy keeps certificates per issuer, so copied production certificates are invisible to a staging issuer, and it orders new ones through the real DNS. Now: a trial copies the certificates under the issuer it will use (or keeps the production issuer with certificates that are not due) and checks the proxy's log for "trying to solve" in its first minute.
- **A commit went out with the owner's private e-mail as author (2026-12-04).** On the new Windows PC the global git e-mail was the private one and the repository had no local one; the chat checked only the diff before the push, not the author. *Prevents it:* every repository sets `user.email` to the noreply address locally, and the check before a push includes `git log origin/<branch>..HEAD --format='%ae'`. The pushed commit stays (C-09); the public repository starts from a fresh history anyway.
