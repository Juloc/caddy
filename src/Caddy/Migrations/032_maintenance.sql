-- The wait page of a host while its app is updated (docs/ARCHITECTURE.md, section 15): set through the door of the apps, cleared by the app or by the expiry round.
-- maintenance_until is the end of the mark (null = off); maintenance_details is the https address the page links as "Details" (null = no link). Setting or clearing is not a route change.
alter table routes add column maintenance_until timestamptz;
alter table routes add column maintenance_details text;
