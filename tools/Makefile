.DEFAULT_GOAL := help
.PHONY: help update-renderer-contract

renderer_test := tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj
renderer_filter := FullyQualifiedName=StrataLint.Scribe.Tests.FormulaCorpusInventoryTests.FixedSyntheticCorpusFreezesRendererBehavior
renderer_digest := tests/StrataLint.Scribe.Tests/Projection/RendererCorpus.sha256

help:
	@echo 'make -C tools update-renderer-contract  Update the fixed synthetic renderer contract'

update-renderer-contract:
	@set -eu; \
	digest='$(renderer_digest)'; \
	capture=$$(mktemp "$(CURDIR)/$$digest.XXXXXX"); \
	trap 'rm -f "$$capture"' EXIT; \
	STRATALINT_CAPTURE_RENDERER_CONTRACT="$$capture" dotnet test "$(renderer_test)" -c Release --filter "$(renderer_filter)"; \
	test "$$(wc -c < "$$capture")" -eq 65 && LC_ALL=C grep -Eq '^[0-9a-f]{64}$$' "$$capture" || exit 1; \
	dotnet test "$(renderer_test)" -c Release --filter "$(renderer_filter)" -p:RendererCorpusDigest="$$capture"; \
	if ! cmp -s "$$capture" "$$digest"; then chmod 644 "$$capture"; mv -f "$$capture" "$$digest"; fi; \
	printf 'updated renderer behavior contract: %s\n' "$$(cat "$$digest")"
