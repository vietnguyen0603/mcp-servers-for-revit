import * as net from "net";
import { hasWireLengths, resolveWireLengths } from "./lengthInput.js";
import { getWireUnits } from "./wireUnits.js";

export class RevitClientConnection {
  host: string;
  port: number;
  socket: net.Socket;
  isConnected: boolean = false;
  responseCallbacks: Map<string, (response: string) => void> = new Map();
  buffer: string = "";

  constructor(host: string, port: number) {
    this.host = host;
    this.port = port;
    this.socket = new net.Socket();
    this.setupSocketListeners();
  }

  private setupSocketListeners(): void {
    this.socket.on("connect", () => {
      this.isConnected = true;
    });

    this.socket.on("data", (data) => {
      // Append received data to the buffer
      const dataString = data.toString();
      this.buffer += dataString;

      // Try to parse a complete JSON response
      this.processBuffer();
    });

    this.socket.on("close", () => {
      this.isConnected = false;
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

        // Create a JSON-RPC compliant request object
        const commandObj = {
          jsonrpc: "2.0",
          method: command,
          params: params,
          id: requestId,
        };

        // Store the callback
        this.responseCallbacks.set(requestId, (responseData) => {
          try {
            const response = JSON.parse(responseData);
            if (response.error) {
              let message = response.error.message || "Unknown error from Revit";
              // JSON-RPC "method not found": this Revit runs an older command set
              if (response.error.code === -32601) {
                message +=
                  ". This Revit's command set does not have this command yet, or it is disabled in Settings. " +
                  "Restart Revit to load the current command set. If it is still missing, the local command registry may be stale; wait for it to refresh, then restart Revit again.";
              }
              reject(new Error(message));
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
            reject(new Error(`Command timed out after ${Math.round(timeoutMs / 1000)} s: ${command}`));
          }
        }, timeoutMs); // default 2 minutes
      } catch (error) {
        reject(error);
      }
    });
  }
}
