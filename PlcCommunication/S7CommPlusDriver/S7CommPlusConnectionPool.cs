#region License
/******************************************************************************
 * S7CommPlusDriver
 *
 * Copyright (C) 2023 Thomas Wiens, th.wiens@gmx.de
 *
 * This file is part of S7CommPlusDriver.
 *
 * S7CommPlusDriver is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Lesser General Public License as
 * published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version.
 /****************************************************************************/
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using S7CommPlusDriver.ClientApi;

namespace S7CommPlusDriver
{
    /// <summary>
    /// Connection pool for high-throughput PLC variable reading.
    /// Manages multiple S7CommPlusConnection instances to parallelize read/write operations,
    /// enabling efficient access to tens of thousands of variables.
    /// </summary>
    public class S7CommPlusConnectionPool : IDisposable
    {
        #region Private Members
        private readonly List<S7CommPlusConnection> m_Connections = new List<S7CommPlusConnection>();
        private readonly object m_Lock = new object();
        private string m_Address;
        private string m_Password;
        private string m_Username;
        private int m_TimeoutMs;
        private int m_PoolSize;
        private bool m_IsConnected;
        private bool m_Disposed;

        // Browse result cache - browse once, share across all connections
        private List<VarInfo> m_CachedVarInfoList;
        #endregion

        #region Public Properties
        /// <summary>
        /// Number of active connections in the pool.
        /// </summary>
        public int ActiveConnections
        {
            get { lock (m_Lock) { return m_Connections.Count; } }
        }

        /// <summary>
        /// Whether the pool is connected.
        /// </summary>
        public bool IsConnected
        {
            get { lock (m_Lock) { return m_IsConnected; } }
        }

        /// <summary>
        /// Pool size (number of parallel connections).
        /// </summary>
        public int PoolSize
        {
            get { return m_PoolSize; }
        }
        #endregion

        /// <summary>
        /// Creates a connection pool.
        /// </summary>
        /// <param name="poolSize">
        /// Number of parallel connections. Typical S7-1200 supports 8-16 connections,
        /// S7-1500 supports 16-32. Recommended: 4-8 for balanced performance.
        /// </param>
        public S7CommPlusConnectionPool(int poolSize = 4)
        {
            if (poolSize < 1) poolSize = 1;
            if (poolSize > 32) poolSize = 32; // PLC connection limit safety
            m_PoolSize = poolSize;
        }

        /// <summary>
        /// Connects all pool connections to the PLC.
        /// </summary>
        /// <param name="address">PLC IP address</param>
        /// <param name="password">PLC password (if set)</param>
        /// <param name="username">PLC username (if set)</param>
        /// <param name="timeoutMs">Read timeout in milliseconds</param>
        /// <returns>0 on success, error code on failure</returns>
        public int Connect(string address, string password = "", string username = "", int timeoutMs = 5000)
        {
            lock (m_Lock)
            {
                if (m_IsConnected)
                {
                    return 0;
                }

                m_Address = address;
                m_Password = password;
                m_Username = username;
                m_TimeoutMs = timeoutMs;

                m_Connections.Clear();

                for (int i = 0; i < m_PoolSize; i++)
                {
                    var conn = new S7CommPlusConnection();
                    int res = conn.Connect(address, password, username, timeoutMs);
                    if (res != 0)
                    {
                        Console.WriteLine($"S7CommPlusConnectionPool - Connect: Connection {i} failed with error {res}");
                        // Disconnect already established connections
                        foreach (var c in m_Connections)
                        {
                            try { c.Disconnect(); } catch { }
                        }
                        m_Connections.Clear();
                        return res;
                    }
                    m_Connections.Add(conn);
                    Console.WriteLine($"S7CommPlusConnectionPool - Connect: Connection {i + 1}/{m_PoolSize} established.");
                }

                m_IsConnected = true;
                Console.WriteLine($"S7CommPlusConnectionPool - Connect: All {m_PoolSize} connections established successfully.");
                return 0;
            }
        }

        /// <summary>
        /// Disconnects all pool connections.
        /// </summary>
        public void Disconnect()
        {
            lock (m_Lock)
            {
                foreach (var conn in m_Connections)
                {
                    try { conn.Disconnect(); } catch { }
                }
                m_Connections.Clear();
                m_IsConnected = false;
                m_CachedVarInfoList = null;
            }
        }

        /// <summary>
        /// Browses PLC variables using the first connection. Results are cached.
        /// </summary>
        /// <param name="varInfoList">Output list of discovered variables</param>
        /// <returns>0 on success</returns>
        public int Browse(out List<VarInfo> varInfoList)
        {
            lock (m_Lock)
            {
                if (m_CachedVarInfoList != null)
                {
                    varInfoList = m_CachedVarInfoList;
                    return 0;
                }
            }

            if (m_Connections.Count == 0)
            {
                varInfoList = new List<VarInfo>();
                return S7Consts.errTCPNotConnected;
            }

            int res = m_Connections[0].Browse(out varInfoList);
            if (res == 0)
            {
                lock (m_Lock)
                {
                    m_CachedVarInfoList = varInfoList;
                }
            }
            return res;
        }

        /// <summary>
        /// Reads a large number of variables in parallel using all pool connections.
        /// Automatically splits the address list across connections for maximum throughput.
        /// </summary>
        /// <param name="addresslist">List of variable addresses to read</param>
        /// <param name="values">Output values for each variable</param>
        /// <param name="errors">Output error codes for each variable</param>
        /// <returns>0 on success</returns>
        public int ReadValues(List<ItemAddress> addresslist, out List<object> values, out List<UInt64> errors)
        {
            int totalCount = addresslist.Count;
            values = new List<object>(new object[totalCount]);
            errors = new List<UInt64>(Enumerable.Repeat(0xffffffffffffffff, totalCount));

            if (totalCount == 0)
            {
                return 0;
            }

            int connCount;
            lock (m_Lock)
            {
                connCount = m_Connections.Count;
                if (connCount == 0)
                {
                    return S7Consts.errTCPNotConnected;
                }
            }

            // Single connection: no parallelism needed
            if (connCount == 1)
            {
                return m_Connections[0].ReadValues(addresslist, out values, out errors);
            }

            // Split addresses evenly across connections
            var partitions = PartitionList(addresslist, connCount);
            var partResults = new PartitionResult[partitions.Count];

            // Execute reads in parallel
            var tasks = new Task[partitions.Count];
            for (int i = 0; i < partitions.Count; i++)
            {
                int idx = i;
                var partition = partitions[idx];
                var conn = m_Connections[idx];

                tasks[idx] = Task.Run(() =>
                {
                    List<object> partValues;
                    List<UInt64> partErrors;
                    int res = conn.ReadValues(partition.Items, out partValues, out partErrors);
                    partResults[idx] = new PartitionResult
                    {
                        Result = res,
                        Values = partValues,
                        Errors = partErrors,
                        StartIndex = partition.StartIndex
                    };
                });
            }

            // Wait for all to complete
            try
            {
                Task.WaitAll(tasks);
            }
            catch (AggregateException ex)
            {
                Console.WriteLine("S7CommPlusConnectionPool - ReadValues: Parallel read error: " + ex.InnerException?.Message);
                return S7Consts.errTCPDataReceive;
            }

            // Merge results back into the output lists
            int firstError = 0;
            for (int i = 0; i < partResults.Length; i++)
            {
                var pr = partResults[i];
                if (pr == null) continue;

                if (pr.Result != 0 && firstError == 0)
                {
                    firstError = pr.Result;
                }

                for (int j = 0; j < pr.Values.Count; j++)
                {
                    values[pr.StartIndex + j] = pr.Values[j];
                    errors[pr.StartIndex + j] = pr.Errors[j];
                }
            }

            return firstError;
        }

        /// <summary>
        /// Writes a large number of variables in parallel using all pool connections.
        /// </summary>
        /// <param name="addresslist">List of variable addresses to write</param>
        /// <param name="values">Values to write</param>
        /// <param name="errors">Output error codes for each variable</param>
        /// <returns>0 on success</returns>
        public int WriteValues(List<ItemAddress> addresslist, List<PValue> values, out List<UInt64> errors)
        {
            int totalCount = addresslist.Count;
            errors = new List<UInt64>(Enumerable.Repeat((UInt64)0, totalCount));

            if (totalCount == 0)
            {
                return 0;
            }

            int connCount;
            lock (m_Lock)
            {
                connCount = m_Connections.Count;
                if (connCount == 0)
                {
                    errors = new List<UInt64>(Enumerable.Repeat(0xffffffffffffffff, totalCount));
                    return S7Consts.errTCPNotConnected;
                }
            }

            if (connCount == 1)
            {
                return m_Connections[0].WriteValues(addresslist, values, out errors);
            }

            // Split addresses and values evenly
            var addrPartitions = PartitionList(addresslist, connCount);
            var valuePartitions = PartitionList(values, connCount);
            var partResults = new PartitionResult[addrPartitions.Count];

            var tasks = new Task[addrPartitions.Count];
            for (int i = 0; i < addrPartitions.Count; i++)
            {
                int idx = i;
                var addrPart = addrPartitions[idx];
                var valPart = valuePartitions[idx];
                var conn = m_Connections[idx];

                tasks[idx] = Task.Run(() =>
                {
                    List<UInt64> partErrors;
                    int res = conn.WriteValues(addrPart.Items, valPart.Items, out partErrors);
                    partResults[idx] = new PartitionResult
                    {
                        Result = res,
                        Errors = partErrors,
                        StartIndex = addrPart.StartIndex
                    };
                });
            }

            try
            {
                Task.WaitAll(tasks);
            }
            catch (AggregateException ex)
            {
                Console.WriteLine("S7CommPlusConnectionPool - WriteValues: Parallel write error: " + ex.InnerException?.Message);
                return S7Consts.errTCPDataReceive;
            }

            int firstError = 0;
            for (int i = 0; i < partResults.Length; i++)
            {
                var pr = partResults[i];
                if (pr == null) continue;

                if (pr.Result != 0 && firstError == 0)
                {
                    firstError = pr.Result;
                }

                for (int j = 0; j < pr.Errors.Count; j++)
                {
                    errors[pr.StartIndex + j] = pr.Errors[j];
                }
            }

            return firstError;
        }

        /// <summary>
        /// High-level batch read for PlcTag objects using parallel connections.
        /// </summary>
        /// <param name="tags">List of PlcTag objects to read</param>
        /// <returns>0 on success</returns>
        public int ReadTags(List<PlcTag> tags)
        {
            if (tags == null || tags.Count == 0) return 0;

            var addresslist = new List<ItemAddress>(tags.Count);
            foreach (var tag in tags)
            {
                addresslist.Add(tag.Address);
            }

            List<object> values;
            List<UInt64> errors;
            int res = ReadValues(addresslist, out values, out errors);

            // Dispatch results to tags
            for (int i = 0; i < tags.Count; i++)
            {
                tags[i].ProcessReadResult(values[i], errors[i]);
            }

            return res;
        }

        /// <summary>
        /// High-level batch write for PlcTag objects using parallel connections.
        /// </summary>
        /// <param name="tags">List of PlcTag objects to write</param>
        /// <returns>0 on success</returns>
        public int WriteTags(List<PlcTag> tags)
        {
            if (tags == null || tags.Count == 0) return 0;

            var addresslist = new List<ItemAddress>(tags.Count);
            var writeValues = new List<PValue>(tags.Count);
            foreach (var tag in tags)
            {
                addresslist.Add(tag.Address);
                writeValues.Add(tag.GetWriteValue());
            }

            List<UInt64> errors;
            int res = WriteValues(addresslist, writeValues, out errors);

            for (int i = 0; i < tags.Count; i++)
            {
                tags[i].ProcessWriteResult(errors[i]);
            }

            return res;
        }

        /// <summary>
        /// Gets a single connection from the pool for operations that require a dedicated connection
        /// (e.g., subscriptions, browsing individual tags by symbol).
        /// </summary>
        /// <param name="index">Connection index (0-based)</param>
        /// <returns>The connection, or null if index is out of range</returns>
        public S7CommPlusConnection GetConnection(int index = 0)
        {
            lock (m_Lock)
            {
                if (index >= 0 && index < m_Connections.Count)
                {
                    return m_Connections[index];
                }
                return null;
            }
        }

        #region Helper Types and Methods

        private class Partition<T>
        {
            public List<T> Items;
            public int StartIndex;
        }

        private class PartitionResult
        {
            public int Result;
            public List<object> Values;
            public List<UInt64> Errors;
            public int StartIndex;
        }

        /// <summary>
        /// Splits a list into N roughly equal partitions, tracking original indices.
        /// </summary>
        private List<Partition<T>> PartitionList<T>(List<T> list, int partitionCount)
        {
            var result = new List<Partition<T>>();
            int totalCount = list.Count;

            // Don't create more partitions than items
            if (partitionCount > totalCount)
            {
                partitionCount = totalCount;
            }

            int baseSize = totalCount / partitionCount;
            int remainder = totalCount % partitionCount;
            int startIndex = 0;

            for (int i = 0; i < partitionCount; i++)
            {
                int size = baseSize + (i < remainder ? 1 : 0);
                if (size == 0) break;

                result.Add(new Partition<T>
                {
                    Items = list.GetRange(startIndex, size),
                    StartIndex = startIndex
                });
                startIndex += size;
            }

            return result;
        }

        #endregion

        #region IDisposable
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!m_Disposed)
            {
                Disconnect();
                m_Disposed = true;
            }
        }

        ~S7CommPlusConnectionPool()
        {
            Dispose(false);
        }
        #endregion
    }
}
