-- Hot is Aurora routing intent; synchronization must not overwrite it.
ALTER TABLE aurora_order_routing ADD COLUMN hot boolean NOT NULL DEFAULT false;
ALTER TABLE aurora_order ADD COLUMN routing_hot boolean NOT NULL DEFAULT false;
