import type { ServiceCommandResult } from '@ambilight/protocol';

export interface Tuning {
  method: 'plane' | 'screen' | 'auto';
  width: number;
  outputWidth: number;
  nv12: boolean;
  transport: 'tcp' | 'udp' | 'udp-fec';
  fps: number;
  idleMs: number;
  blankMs: number;
}

export interface Target extends Tuning {
  host: string;
  port: number;
  priority: number;
  enabled: boolean;
}

export interface Status {
  serviceSeconds?: number;
  outputs: { hyperhdr: Target };
  capture: { code: number; method: string | null; comparison: string | null; state: string; error: string | null; fps: number; sample: string | null; requestWidth: number; requestHeight: number; width: number; height: number };
  hyperhdr: { connected: boolean; replies: number; framesSent?: number; sendErrors?: number; connectedSeconds?: number; drops?: number; lastDrop?: string | null; lastError: string | null } | null;
}

export type ServiceLink =
  | { kind: 'checking' }
  | { kind: 'down'; reason: 'not-running' | 'not-responding' | 'unavailable'; detail?: string }
  | { kind: 'up'; status: Status };

export interface ServiceApi {
  subscribe(cb: (link: ServiceLink) => void): () => void;
  requestStatus(): void;
  command(command: 'pause' | 'resume'): Promise<ServiceCommandResult>;
  setOutputs(target: Target): Promise<ServiceCommandResult>;
  start(): Promise<void>;
}
