-- Add subscription_period column to tblregistration to store 'Monthly' or 'Yearly'
ALTER TABLE tblregistration ADD COLUMN IF NOT EXISTS subscription_period VARCHAR(50);
