-- Preserve revisions and suppress shared defaults when a company deletes a type.
ALTER TABLE aurora_equipment_type_override ADD COLUMN deleted_at timestamptz;
ALTER TABLE routing_equipment_type ADD COLUMN deleted_at timestamptz;
