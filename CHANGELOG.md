# Changelog

## Unreleased

Reject nonzero feature values and gate thresholds that round to zero when parsed as doubles.

Preserve reference standard deviations for very small nonconstant features by scaling variance increments before squaring. Add a regression test for the resulting gate behavior.

## 0.2.0 — 2026-12-12

Add an optional caller-selected maximum absolute standardized mean-difference gate. Ratios above the limit or undefined because the reference scale is zero cause exit 1 with a JSON report. Equality passes; the default remains report-only. The gate is not a statistical test.

## 0.1.0 — 2026-11-24

Compare two bounded numeric-feature JSONL files, with exact input hashes, per-feature mean/population standard deviation/range, signed reference-standardized mean difference, reference-range exceedance counts and exact ID overlap count. Include synthetic examples, strict validation, tests and three-platform CI. These are descriptive statistics, not model training or a statistical drift test. See the [bounded roadmap](ROADMAP.md) for the later optional gate.
