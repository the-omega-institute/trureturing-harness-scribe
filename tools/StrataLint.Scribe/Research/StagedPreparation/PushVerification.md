

## Push verification
A host hook may silently block `git push`; the env prefix above disables it. After pushing, prove the push with `git ls-remote origin <branch>` equal to `git rev-parse HEAD` and report both SHAs; a local HEAD alone is not a push.
