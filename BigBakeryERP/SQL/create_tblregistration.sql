CREATE TABLE IF NOT EXISTS tblregistration (
    id SERIAL PRIMARY KEY,
    company_name VARCHAR(255),
    mobile_no VARCHAR(50),
    email VARCHAR(255),
    city VARCHAR(255),
    no_of_branches INTEGER,
    plan VARCHAR(50),
    created_at TIMESTAMP DEFAULT NOW()
);
