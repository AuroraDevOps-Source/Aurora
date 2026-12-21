-- Appointment requirements are Aurora routing intent and survive business-data refreshes.
ALTER TABLE aurora_order_routing ADD COLUMN appointment_required boolean NOT NULL DEFAULT false;
ALTER TABLE aurora_order ADD COLUMN routing_appointment_required boolean NOT NULL DEFAULT false;
