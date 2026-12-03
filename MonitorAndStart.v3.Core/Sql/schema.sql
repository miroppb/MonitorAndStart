CREATE TABLE IF NOT EXISTS `jobs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `enabled` int(1) NOT NULL DEFAULT 1,
  `pcname` text DEFAULT NULL,
  `type` int(5) NOT NULL DEFAULT 0,
  `name` text DEFAULT NULL,
  `json` longtext DEFAULT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `workflows` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `pcname` text DEFAULT NULL,
  `name` text DEFAULT NULL,
  `enabled` int(1) NOT NULL DEFAULT 1,
  `runonstart` int(1) DEFAULT 0,
  `notify` int(1) DEFAULT 0,
  `lastrun` datetime DEFAULT NULL,
  `nexttimetorun` datetime DEFAULT NULL,
  `graphjson` longtext DEFAULT NULL,
  `schedulejson` longtext DEFAULT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `settings` (
  `id` INT(11) NOT NULL AUTO_INCREMENT,
  `pcname` TEXT NOT NULL,
  `notificationengine` TEXT,
  `apichannel` TEXT,
  `console` INT(11) NULL DEFAULT NULL,
  `runserver` TINYINT(1) NULL DEFAULT NULL,
  `serverport` SMALLINT(6) NULL DEFAULT NULL,
  `webusername` TEXT NULL,
  `webpassword` TEXT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `logs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `pcname` tinytext NOT NULL,
  `datetime` datetime NOT NULL,
  `log` text NOT NULL,
  PRIMARY KEY (`id`) USING BTREE
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `workflow_runs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `workflow_id` int(11) NOT NULL,
  `pcname` text,
  `started_utc` datetime NOT NULL,
  `ended_utc` datetime NOT NULL,
  `success` tinyint(1) NOT NULL,
  `failure_reason` text,
  PRIMARY KEY (`id`),
  KEY `idx_workflow_runs_workflow` (`workflow_id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;

CREATE TABLE IF NOT EXISTS `step_runs` (
  `id` int(11) NOT NULL AUTO_INCREMENT,
  `run_id` int(11) NOT NULL,
  `node_id` varchar(64) NOT NULL,
  `job_id` int(11) NULL,
  `outcome` int(5) NOT NULL,
  `attempts` int(5) NOT NULL,
  `duration_ms` bigint NOT NULL,
  `error` text,
  `started_utc` datetime NOT NULL,
  PRIMARY KEY (`id`),
  KEY `idx_step_runs_run` (`run_id`)
) ENGINE=InnoDB AUTO_INCREMENT=1;