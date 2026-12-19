import { createContext, useContext } from "react";

export const ScreenSession = createContext({ ready: true, revision: 0 });
export const useScreenSession = () => useContext(ScreenSession);
