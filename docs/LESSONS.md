# Lessons

What went wrong in this app, so it happens once (DOC-06, C-19). Read the base's `base/LESSONS.md` too.

- **A test proxy on the staging issuer ordered certificates for every real name** (2026-12-01, the trial of 1.0). Why: Caddy keeps certificates per issuer, so copied production certificates are invisible to a staging issuer, and it orders new ones through the real DNS. Now: a trial copies the certificates under the issuer it will use (or keeps the production issuer with certificates that are not due) and checks the proxy's log for "trying to solve" in its first minute.
