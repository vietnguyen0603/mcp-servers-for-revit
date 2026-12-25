import * as net from "net";
import { hasWireLengths, resolveWireLengths } from "./lengthInput.js";
import { getWireUnits } from "./wireUnits.js";

export class RevitClientConnection {
  host: string;
  port: number;
  /** Session identity from discovery; null keeps today's wire format. */
  sessionId: string | null;
  socket: net.Socket;
  isConnected: boolean = false;
  responseCallbacks: Map<string, (response: string) => void> = new Map();
  buffer: string = "";

  constructor(host: string, port: number, sessionId?: string | null) {
    this.host = host;
    this.port = port;
    this.sessionId = sessionId ?? null;
    this.socket = new net.Socket();
    this.socket.setEncoding("utf8");
    this.setupSocketListeners();
  }

  private setupSocketListeners(): void {
    this.socket.on("connect", () => {
      this.isConnected = true;
    });

    this.socket.on("data", (data) => {
      const dataString = typeof data === "string" ? data : data.toString("utf8");
      this.buffer += dataString;

      // Try to parse a complete JSON response
      this.processBuffer();
    });

    this.socket.on("close", () => {
      this.isConnected = false;
      this.failPending(
        "The connection to Revit closed before a response arrived. The command result is unknown — " +
          "it may have run or may still be running in Revit. Check the model state before retrying."
      );
    });

    this.socket.on("error", (error) => {
      console.error("RevitClientConnection error:", error);
      this.isConnected = false;
    });
  }

  private processBuffer(): void {
    try {
      // Try to parse JSON
      const response = JSON.parse(this.buffer);
      // If parsing succeeds, handle the response and clear the buffer
      this.handleResponse(this.buffer);
      this.buffer = "";
    } catch (e) {
      // If parsing fails, the data may be incomplete; keep waiting for more
    }
  }

  public connect(): boolean {
    if (this.isConnected) {
      return true;
    }

    try {
      this.socket.connect(this.port, this.host);
      return true;
    } catch (error) {
      console.error("Failed to connect:", error);
      return false;
    }
  }

  public disconnect(): void {
    this.socket.end();
    this.isConnected = false;
  }

  private generateRequestId(): string {
    return Date.now().toString() + Math.random().toString().substring(2, 8);
  }

  private handleResponse(responseData: string): void {
    try {
      const response = JSON.parse(responseData);
      // Get the ID from the response
      const requestId = response.id || "default";

      const callback = this.responseCallbacks.get(requestId);
      if (callback) {
        callback(responseData);
        this.responseCallbacks.delete(requestId);
      }
    } catch (error) {
      console.error("Error parsing response:", error);
    }
  }

  /**
   * Sends a command. Length strings parsed by the wire length schemas (e.g.
   * 11'-4") are resolved to the active wire unit here, so every tool gets
   * them right even when it does not go through sendDocumentationCommand.
   */
  public async sendCommand(command: string, params: any = {}, timeoutMs = 120000): Promise<any> {
    const resolved = hasWireLengths(params)
      ? resolveWireLengths(params, (await getWireUnits(this)).wireUnit)
      : params;
    return this.sendRaw(command, resolved, timeoutMs);
  }

  private sendRaw(command: string, params: any, timeoutMs: number): Promise<any> {
    return new Promise((resolve, reject) => {
      try {
        if (!this.isConnected) {
          this.connect();
        }

        // Generate a request ID
        const requestId = this.generateRequestId();

        // Create a JSON-RPC compliant request object. A discovered session also
        // carries its identity and this call's timeout so the plugin can drop the
        // call before it starts; old plugins ignore both fields.
        const commandObj: Record<string, unknown> = {
          jsonrpc: "2.0",
          method: command,
          params: params,
          id: requestId,
        };
        if (this.sessionId) {
          commandObj.sessionId = this.sessionId;
          const margin = Math.min(1000, Math.max(10, Math.round(timeoutMs * 0.1)));
          commandObj.timeoutMs = Math.max(1, timeoutMs - margin);
        }

        // Store the callback
        this.responseCallbacks.set(requestId, (responseData) => {
          try {
            const response = JSON.parse(responseData);
            if (response.error) {
              reject(new Error(this.renderRevitError(response.error)));
            } else {
              resolve(response.result);
            }
          } catch (error) {
            if (error instanceof Error) {
              reject(new Error(`Failed to parse response: ${error.message}`));
            } else {
              reject(new Error(`Failed to parse response: ${String(error)}`));
            }
          }
        });

        // Send the command
        const commandString = JSON.stringify(commandObj);
        this.socket.write(commandString);

        // Set a timeout
        setTimeout(() => {
          if (this.responseCallbacks.has(requestId)) {
            this.responseCallbacks.delete(requestId);
            reject(
              new Error(
                `Command timed out after ${Math.round(timeoutMs / 1000)} s: ${command}. ` +
                  "The result is unknown — the command may have run or may still be running in Revit. " +
                  "Check the model state before retrying."
              )
            );
            // Destroy the socket so the plugin can drop this call if it was queued.
            this.dropConnection();
          }
        }, timeoutMs); // default 2 minutes
      } catch (error) {
        reject(error);
      }
    });
  }

  private renderRevitError(error: { code?: unknown; message?: unknown; data?: unknown }): string {
    const code = error.code;
    if (code === -32001) {
      const data = (typeof error.data === "object" && error.data !== null ? error.data : {}) as Record<
        string,
        unknown
      >;
      const expected = typeof data.expectedSessionId === "string" ? data.expectedSessionId : "unknown";
      const actual = typeof data.actualSessionId === "string" ? data.actualSessionId : "unknown";
      return (
        `Revit session mismatch: the command was not started. This chat selected Revit session ${expected}, ` +
        `but port ${this.port} now answers as session ${actual}. Nothing ran. Do not retry on another Revit ` +
        `automatically; call list_revit_sessions and ask the user to choose again.`
      );
    }
    if (code === -32002) {
      return (
        `Revit is busy with another command, so this call was not started. Nothing ran and it is safe to retry ` +
        `the same call with the same revitSession once Revit is free.`
      );
    }
    let message = typeof error.message === "string" && error.message ? error.message : "Unknown error from Revit";
    // JSON-RPC "method not found": this Revit runs an older command set
    if (code === -32601) {
      message +=
        ". This Revit's command set does not have this command yet, or it is disabled in Settings. " +
        "Restart Revit to load the current command set. If it is still missing, the local command registry may be stale; wait for it to refresh, then restart Revit again.";
    }
    return message;
  }

  private dropConnection(): void {
    this.failPending(
      "The socket to Revit was closed after a timeout. The result of pending commands is unknown — " +
        "they may have run in Revit. Check the model state before retrying."
    );
    this.socket.destroy();
  }

  private failPending(reason: string): void {
    if (this.responseCallbacks.size === 0) return;
    const synthetic = JSON.stringify({ error: { code: -32000, message: reason } });
    const callbacks = [...this.responseCallbacks.values()];
    this.responseCallbacks.clear();
    for (const callback of callbacks) callback(synthetic);
  }
}
