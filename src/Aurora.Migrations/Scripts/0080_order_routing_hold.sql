-- Aurora routing holds are independent of native execution statuses and sync data.
ALTER TABLE aurora_order_routing ADD COLUMN hold boolean NOT NULL DEFAULT false;
ALTER TABLE aurora_order ADD COLUMN routing_hold boolean NOT NULL DEFAULT false;
