using System;

namespace MultiSkyLineII
{
    public struct MultiplayerResourceState
    {
        public string Name;
        public int Money;
        public int Population;
        public int ElectricityProduction;
        public int ElectricityConsumption;
        public int ElectricityFulfilledConsumption;
        public int FreshWaterCapacity;
        public int FreshWaterConsumption;
        public int FreshWaterFulfilledConsumption;
        public int SewageCapacity;
        public int SewageConsumption;
        public int SewageFulfilledConsumption;
        public int GarbageProduction;
        public int GarbageProcessingCapacity;
        public int GarbageProcessed;
        public int PingMs;
        public bool HasElectricityOutsideConnection;
        public bool HasWaterOutsideConnection;
        public bool HasSewageOutsideConnection;
        public bool HasRoadOutsideConnection;
        public int RoadOutsideConnectionCount;
        public bool HasTrainOutsideConnection;
        public bool HasShipOutsideConnection;
        public bool HasAirOutsideConnection;
        public int CrossCityTradeIncome;
        public bool IsPaused;
        public int SimulationSpeed;
        public string SimulationDateText;
        public DateTime TimestampUtc;
    }
}
