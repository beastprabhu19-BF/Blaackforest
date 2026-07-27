using System;
using System.Data;
using Npgsql;

namespace Inspect
{
    class Program
    {
        static void Main()
        {
            string connStr = "Host=node255118-bigdbiz.in1.cloudlets.co.in;Port=11271;Database=BlaackforestNew;Username=webadmin;Password=BROyki85042;Pooling=true;";
            using (var conn = new NpgsqlConnection(connStr))
            {
                conn.Open();
                Console.WriteLine("Connection opened successfully!");

                // Inspect columns of tblsales
                using (var cmd = new NpgsqlCommand(@"
                    SELECT column_name, data_type 
                    FROM information_schema.columns 
                    WHERE table_name = 'tblitems'", conn))
                {
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            Console.WriteLine($"{reader["column_name"]} : {reader["data_type"]}");
                        }
                    }
                }
            }
        }
    }
}
