-- the apply that brings the gateway addresses of this machine into the running configuration has its own kind
alter table revisions drop constraint revisions_kind_check;
alter table revisions add constraint revisions_kind_check check (kind in ('apply', 'back_to', 'adopt', 'app', 'shield', 'gateways'));
