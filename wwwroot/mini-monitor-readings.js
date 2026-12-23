const MINI_MONITOR_SENSOR_TYPES = {
  Clock: "Clock speed",
  Control: "Control level",
  Fan: "Fan speed",
  Load: "Usage",
  SmallData: "Data",
  Throughput: "Transfer speed"
};

function miniMonitorLabel(reading) {
  if (reading.sensorType === "Frame rate") return reading.name;
  return [reading.name, miniMonitorType(reading)].filter(Boolean).join(" · ");
}

function miniMonitorType(reading) {
  return MINI_MONITOR_SENSOR_TYPES[reading.sensorType] || reading.sensorType;
}

function miniMonitorReading(sensor) {
  return {
    id: sensor.id,
    name: sensor.name,
    hardwareName: sensor.hardwareName || sensor.category,
    sensorType: sensor.sensorType,
    unit: sensor.unit,
    category: sensor.category
  };
}

function miniMonitorReadings(config, suggested) {
  return config?.readings ?? suggested ?? [];
}
