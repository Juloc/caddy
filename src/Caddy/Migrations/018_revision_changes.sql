-- What each revision changed, in words-data (kind, host, before and after target), kept with the revision so the history can say it without recomputing (REDESIGN, "Verlauf").
alter table revisions add column changes jsonb not null default '[]';
